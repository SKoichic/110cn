using System.Buffers;
using System.Buffers.Binary;
using System.IO.MemoryMappedFiles;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Infrastructure.Resources;

/// <summary>Provider-owned, bounded memoization of pure resource preparation. Never stores player state.</summary>
/// <remarks>
/// 启动加载时只把 key -> (offset,length) 索引读入托管堆，payload 留在内存映射视图中按需切片；
/// 本轮新准备的条目以 Inline byte[] 保存。旧实现把整份 pvf-prepared-v1.bin（实测约 300MB）
/// 解成 Dictionary&lt;string,byte[]&gt; 常驻，这里对照 86 版本 PvfFileMap 的按需读取思路消除这块常驻。
/// </remarks>
internal sealed class PvfPreparationCache : IDisposable
{
    private static readonly byte[] Header="S9A1PREP2"u8.ToArray();
    private const int TrailerBytes=32;
    private static readonly JsonSerializerOptions Json=new() { MaxDepth=128 };

    // Offset >= 0 指向 mmap 视图中的文件偏移；Inline != null 表示本轮新写入的独占 payload。
    private readonly record struct Entry(int Offset, int Length, byte[]? Inline);

    private readonly object _gate=new();
    private readonly string _path,_identity;
    private readonly int _maxEntries;
    private readonly long _maxBytes;
    private readonly Dictionary<string,Entry> _entries=new(StringComparer.Ordinal);
    private readonly HashSet<string> _accessedCategories=new(StringComparer.Ordinal);
    private MemoryMappedFile? _mmap;
    private MemoryMappedViewAccessor? _view;
    private bool _loaded,_dirty,_disposed,_unusedEvictionExhausted;
    private long _bytes,_hits,_misses;
    private int _prunedEntries;
    private long _prunedBytes;
    private readonly HashSet<string> _skipped=new(StringComparer.Ordinal);
    internal string Skipped {get{lock(_gate)return string.Join(",",_skipped.Order());}}
    internal (int Entries,long Bytes) Pruned {get{lock(_gate)return(_prunedEntries,_prunedBytes);}}
    private void Skip(string category,string reason){lock(_gate){if(_skipped.Count<32)_skipped.Add(category+":"+reason);}}
    internal PvfPreparationCache(string directory,string identity,int maxEntries=1_572_864,long maxBytes=768L*1024*1024)
    {
        if(maxEntries<1||maxBytes<1)throw new ArgumentOutOfRangeException(nameof(maxEntries));
        _path=Path.Combine(directory,"pvf-prepared-v1.bin");_identity=identity;_maxEntries=maxEntries;_maxBytes=maxBytes;
    }
    internal (int Entries,long Bytes,long Hits,long Misses) Info
    {
        get{lock(_gate)return(_entries.Count,_bytes,Volatile.Read(ref _hits),Volatile.Read(ref _misses));}
    }
    private static string CategoryOf(string compositeKey)
    {
        int sep=compositeKey.IndexOf('\0');
        return sep>=0?compositeKey[..sep]:compositeKey;
    }
    private void RemoveCategoryEntriesLocked(string category,string? exceptKey=null)
    {
        string prefix=category+"\0";
        List<string>? stale=null;
        foreach(var row in _entries)
        {
            if(row.Key.StartsWith(prefix,StringComparison.Ordinal)&&!string.Equals(row.Key,exceptKey,StringComparison.Ordinal))
                (stale??=[]).Add(row.Key);
        }
        if(stale is null)return;
        foreach(string key in stale)
        {
            if(_entries.Remove(key,out var payload))
            {
                long c=Cost(key,payload);
                _bytes-=c;_prunedEntries++;_prunedBytes+=c;_dirty=true;
            }
        }
    }
    private void EvictUnusedCategoriesLocked(long neededBytes,bool needEntrySlot)
    {
        if(_unusedEvictionExhausted||_accessedCategories.Count==0||_entries.Count==0)return;
        List<string>? stale=null;
        long freed=0;
        int removed=0;
        bool reachedEnd=true;
        foreach(var row in _entries)
        {
            if(_accessedCategories.Contains(CategoryOf(row.Key)))continue;
            stale??=[];
            stale.Add(row.Key);
            freed+=Cost(row.Key,row.Value);
            removed++;
            if(neededBytes<=_maxBytes-(_bytes-freed)&&(!needEntrySlot||_entries.Count-removed<_maxEntries))
            {
                reachedEnd=false;
                break;
            }
        }
        if(reachedEnd)
            _unusedEvictionExhausted=true;
        if(stale is null)return;
        foreach(string key in stale)
        {
            if(_entries.Remove(key,out var payload))
            {
                long c=Cost(key,payload);
                _bytes-=c;_prunedEntries++;_prunedBytes+=c;_dirty=true;
            }
        }
    }
    private void PruneUnusedCategoriesLocked()
    {
        if(_accessedCategories.Count==0||_entries.Count==0)return;
        List<string>? stale=null;
        foreach(var row in _entries)
            if(!_accessedCategories.Contains(CategoryOf(row.Key)))
                (stale??=[]).Add(row.Key);
        if(stale is null)return;
        foreach(string key in stale)
        {
            if(_entries.Remove(key,out var payload))
            {
                long c=Cost(key,payload);
                _bytes-=c;_prunedEntries++;_prunedBytes+=c;_dirty=true;
            }
        }
    }

    // 映射条目只在短暂 rented buffer 中反序列化，绝不把整份 payload 拷贝进托管堆。
    private T Deserialize<T>(in Entry entry) where T:class
    {
        if(entry.Inline is { } inline)
            return JsonSerializer.Deserialize<T>(inline.AsSpan(0,entry.Length),Json)!;
        var view=_view;
        if(view is null||entry.Length==0)
            return JsonSerializer.Deserialize<T>(ReadOnlySpan<byte>.Empty,Json)!;
        byte[] rented=ArrayPool<byte>.Shared.Rent(entry.Length);
        try
        {
            view.ReadArray(entry.Offset,rented,0,entry.Length);
            return JsonSerializer.Deserialize<T>(rented.AsSpan(0,entry.Length),Json)!;
        }
        finally{ArrayPool<byte>.Shared.Return(rented);}
    }

    internal T Cached<T>(string category,string key,Func<T> factory,bool replaceCategory=false) where T:class
    {
        string name=category+"\0"+key;
        if(Encoding.UTF8.GetByteCount(name)>1024) return factory();
        Entry entry;
        bool found;
        lock(_gate){ObjectDisposedException.ThrowIf(_disposed,this);Load();_accessedCategories.Add(category);found=_entries.TryGetValue(name,out entry);}
        if(found)
        {
            try
            {
                T value=Deserialize<T>(entry);
                Interlocked.Increment(ref _hits);
                return value;
            }
            catch(Exception error) when(error is JsonException or NotSupportedException or ArgumentException)
            {lock(_gate){if(_entries.Remove(name))_bytes-=Cost(name,entry);_dirty=true;}}
        }
        Interlocked.Increment(ref _misses);
        // The factory owns rejection and must finish before anything is published.
        T result=factory();
        byte[] payload;
        try{payload=JsonSerializer.SerializeToUtf8Bytes(result,Json);}
        catch(Exception error) when(error is JsonException or NotSupportedException or ArgumentException){Skip(category,error.GetType().Name);return result;}
        var admitted=new Entry(-1,payload.Length,payload);
        long cost=Cost(name,admitted);
        lock(_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed,this);
            if(replaceCategory)
                RemoveCategoryEntriesLocked(category,name);
            if(!_entries.ContainsKey(name)&&payload.Length<=128*1024*1024&&cost<=_maxBytes)
            {
                if(_entries.Count>=_maxEntries||cost>_maxBytes-_bytes)
                    EvictUnusedCategoriesLocked(cost,_entries.Count>=_maxEntries);
                if(_entries.Count<_maxEntries&&cost<=_maxBytes-_bytes)
                {_entries.Add(name,admitted);_bytes+=cost;_dirty=true;}
                else Skip(category,"admission-"+payload.Length);
            }
            else if(!_entries.ContainsKey(name))Skip(category,"admission-"+payload.Length);
        }
        return result;
    }
    private static long Cost(string key,in Entry entry)=>Encoding.UTF8.GetByteCount(key)+entry.Length+40L;
    internal void WarmUp(){lock(_gate){ObjectDisposedException.ThrowIf(_disposed,this);Load();}}
    private void Load()
    {
        if(_loaded)return;_loaded=true;
        FileStream? stream=null;
        MemoryMappedFile? mapped=null;
        MemoryMappedViewAccessor? view=null;
        try
        {
            const int ChunkBufferBytes=1024*1024;
            stream=new FileStream(_path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,ChunkBufferBytes,FileOptions.SequentialScan);
            long fileLength=stream.Length;
            if(fileLength<Header.Length+TrailerBytes+8||fileLength>_maxBytes+4096||fileLength>int.MaxValue)return;
            int bodyLength=(int)(fileLength-TrailerBytes);
            int offset=0,bufPos=0,bufLen=0;
            byte[] readBuf=GC.AllocateUninitializedArray<byte>(Math.Min(ChunkBufferBytes,Math.Max(4096,bodyLength)));
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            void ReadBody(Span<byte> target)
            {
                if(target.Length>bodyLength-offset)throw new InvalidDataException();
                int written=0;
                while(written<target.Length)
                {
                    int avail=bufLen-bufPos;
                    if(avail==0)
                    {
                        int remainBody=bodyLength-offset;
                        int toRead=Math.Min(readBuf.Length,remainBody);
                        int got=stream!.Read(readBuf,0,toRead);
                        if(got<=0)throw new InvalidDataException();
                        hash.AppendData(readBuf.AsSpan(0,got));
                        bufPos=0;bufLen=got;avail=got;
                    }
                    int copy=Math.Min(avail,target.Length-written);
                    readBuf.AsSpan(bufPos,copy).CopyTo(target.Slice(written,copy));
                    bufPos+=copy;written+=copy;offset+=copy;
                }
            }
            // 与 ReadBody 同样推进 hash/offset，但不把 payload 复制进任何数组。
            void SkipBody(int count)
            {
                while(count>0)
                {
                    int avail=bufLen-bufPos;
                    if(avail==0)
                    {
                        int remainBody=bodyLength-offset;
                        int toRead=Math.Min(readBuf.Length,Math.Min(remainBody,count));
                        int got=stream!.Read(readBuf,0,toRead);
                        if(got<=0)throw new InvalidDataException();
                        hash.AppendData(readBuf.AsSpan(0,got));
                        bufPos=0;bufLen=got;avail=got;
                    }
                    int take=Math.Min(avail,count);
                    bufPos+=take;count-=take;offset+=take;
                }
            }
            int ReadInt()
            {
                Span<byte> buf=stackalloc byte[4];
                ReadBody(buf);
                return BinaryPrimitives.ReadInt32LittleEndian(buf);
            }
            Span<byte> headerBuf=stackalloc byte[Header.Length];
            ReadBody(headerBuf);
            if(!headerBuf.SequenceEqual(Header))return;
            int idLength=ReadInt();
            if(idLength<0||idLength>bodyLength-offset-4)throw new InvalidDataException();
            byte[] idBytes=idLength==0?[]:GC.AllocateUninitializedArray<byte>(idLength);
            if(idLength>0)ReadBody(idBytes);
            string storedIdentity=Encoding.UTF8.GetString(idBytes);
            if(storedIdentity!=_identity)return;
            int count=ReadInt();
            if(count<0||count>_maxEntries)return;
            var loaded=new Dictionary<string,Entry>(count,StringComparer.Ordinal);
            long loadedBytes=0;
            byte[] keyBuf=new byte[1024];
            for(int i=0;i<count;i++)
            {
                int keyLength=ReadInt();
                if(keyLength<1||keyLength>1024||keyLength>bodyLength-offset-4)throw new InvalidDataException();
                ReadBody(keyBuf.AsSpan(0,keyLength));
                string key=Encoding.UTF8.GetString(keyBuf,0,keyLength);
                int length=ReadInt();
                if(length<0||length>128*1024*1024||length>bodyLength-offset)throw new InvalidDataException();
                var entry=new Entry(offset,length,null);
                SkipBody(length);
                long cost=Cost(key,entry);
                if(cost>_maxBytes-loadedBytes||!loaded.TryAdd(key,entry))throw new InvalidDataException();
                loadedBytes+=cost;
            }
            if(offset!=bodyLength)throw new InvalidDataException();
            Span<byte> actualDigest=stackalloc byte[TrailerBytes];
            Span<byte> expectedDigest=stackalloc byte[TrailerBytes];
            hash.GetHashAndReset(actualDigest);
            stream!.ReadExactly(expectedDigest);
            if(!actualDigest.SequenceEqual(expectedDigest))throw new InvalidDataException();

            // 校验通过后才建立映射：损坏/身份不符的文件不占用映射句柄。
            // leaveOpen:false 由 mmap 接管 stream，成功后置空避免 finally 重复释放。
            mapped=MemoryMappedFile.CreateFromFile(stream,null,0,MemoryMappedFileAccess.Read,HandleInheritability.None,leaveOpen:false);
            stream=null;
            view=mapped.CreateViewAccessor(0,bodyLength,MemoryMappedFileAccess.Read);
            _mmap=mapped;_view=view;
            mapped=null;view=null;

            _entries.EnsureCapacity(loaded.Count);
            foreach(var row in loaded)_entries.Add(row.Key,row.Value);
            _bytes=loadedBytes;
        }
        catch(Exception error) when(error is IOException or InvalidDataException or UnauthorizedAccessException or FormatException or ArgumentException)
        {_entries.Clear();_bytes=0;ReleaseMapping();}
        finally
        {
            if(view!=null){try{view.Dispose();}catch{}}
            if(mapped!=null){try{mapped.Dispose();}catch{}}
            if(stream!=null){try{stream.Dispose();}catch{}}
        }
    }
    private void ReleaseMapping()
    {
        var view=_view;_view=null;
        if(view!=null){try{view.Dispose();}catch{}}
        var mmap=_mmap;_mmap=null;
        if(mmap!=null){try{mmap.Dispose();}catch{}}
    }
    // Flush 覆盖文件后旧偏移全部失效：按新布局重建映射并回填 map 条目偏移。
    // 重建失败时丢弃 map 条目让下次访问重新准备，避免用旧偏移读到错位数据。
    private void RemapAfterFlush(Dictionary<string,int> newOffsets)
    {
        FileStream? stream=null;
        MemoryMappedFile? mapped=null;
        MemoryMappedViewAccessor? view=null;
        try
        {
            stream=new FileStream(_path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,64*1024,FileOptions.RandomAccess);
            int bodyLength=(int)(stream.Length-TrailerBytes);
            mapped=MemoryMappedFile.CreateFromFile(stream,null,0,MemoryMappedFileAccess.Read,HandleInheritability.None,leaveOpen:false);
            stream=null;
            view=mapped.CreateViewAccessor(0,bodyLength,MemoryMappedFileAccess.Read);
            _mmap=mapped;_view=view;
            mapped=null;view=null;
            var stale=new List<string>();
            foreach(var row in _entries)
            {
                if(row.Value.Inline is not null)continue;
                if(newOffsets.TryGetValue(row.Key,out int offset))
                    _entries[row.Key]=new Entry(offset,row.Value.Length,null);
                else stale.Add(row.Key);
            }
            foreach(string key in stale){if(_entries.Remove(key,out var e))_bytes-=Cost(key,e);}
        }
        catch(Exception error) when(error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            var stale=new List<string>();
            foreach(var row in _entries)if(row.Value.Inline is null)stale.Add(row.Key);
            foreach(string key in stale){if(_entries.Remove(key,out var e))_bytes-=Cost(key,e);}
            ReleaseMapping();
        }
        finally
        {
            if(view!=null){try{view.Dispose();}catch{}}
            if(mapped!=null){try{mapped.Dispose();}catch{}}
            if(stream!=null){try{stream.Dispose();}catch{}}
        }
    }
    // Only successful complete startup invokes Flush. A fixed pending name bounds disk use;
    // FileShare.None prevents another provider from writing/deleting our pending snapshot.
    internal void Flush(bool pruneUnusedCategories=false)
    {
        lock(_gate)
        {
            if(_disposed)return;
            if(pruneUnusedCategories)PruneUnusedCategoriesLocked();
            if(!_dirty)return;
            string pending=_path+".pending";bool owned=false;FileStream? guard=null;
            try
            {
                const int ChunkBufferBytes=1024*1024;
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                guard=new FileStream(_path+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
                // 覆盖文件后旧映射失效：记录每条 payload 在新 body 中的偏移，重建映射时回填。
                var newOffsets=new Dictionary<string,int>(StringComparer.Ordinal);
                using(var stream=new FileStream(pending,FileMode.Create,FileAccess.Write,FileShare.None,ChunkBufferBytes,FileOptions.SequentialScan))
                {
                    owned=true;
                    using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    byte[] writeBuf=GC.AllocateUninitializedArray<byte>(ChunkBufferBytes);
                    int writePos=0,bodyOffset=0;
                    void Drain()
                    {
                        if(writePos==0)return;
                        var span=writeBuf.AsSpan(0,writePos);
                        hash.AppendData(span);
                        stream.Write(span);
                        writePos=0;
                    }
                    void WriteRaw(ReadOnlySpan<byte> data)
                    {
                        bodyOffset+=data.Length;
                        if(data.Length>=writeBuf.Length)
                        {
                            Drain();
                            hash.AppendData(data);
                            stream.Write(data);
                            return;
                        }
                        if(writePos+data.Length>writeBuf.Length)Drain();
                        data.CopyTo(writeBuf.AsSpan(writePos));
                        writePos+=data.Length;
                    }
                    void WriteInt(int value)
                    {
                        Span<byte> buf=stackalloc byte[4];
                        BinaryPrimitives.WriteInt32LittleEndian(buf,value);
                        WriteRaw(buf);
                    }
                    void WritePayload(Entry entry)
                    {
                        if(entry.Inline is { } inline){WriteRaw(inline.AsSpan(0,entry.Length));return;}
                        var view=_view;
                        if(view is null||entry.Length==0)return;
                        byte[] rented=ArrayPool<byte>.Shared.Rent(entry.Length);
                        try
                        {
                            view.ReadArray(entry.Offset,rented,0,entry.Length);
                            WriteRaw(rented.AsSpan(0,entry.Length));
                        }
                        finally{ArrayPool<byte>.Shared.Return(rented);}
                    }
                    WriteRaw(Header);
                    byte[] idBytes=Encoding.UTF8.GetBytes(_identity);
                    WriteInt(idBytes.Length);WriteRaw(idBytes);
                    WriteInt(_entries.Count);
                    byte[] keyBuf=new byte[1024];
                    foreach(var row in _entries)
                    {
                        int keyLen=Encoding.UTF8.GetBytes(row.Key,keyBuf);
                        WriteInt(keyLen);WriteRaw(keyBuf.AsSpan(0,keyLen));
                        WriteInt(row.Value.Length);
                        newOffsets[row.Key]=bodyOffset;
                        WritePayload(row.Value);
                    }
                    Drain();
                    Span<byte> trailer=stackalloc byte[TrailerBytes];
                    hash.GetHashAndReset(trailer);
                    stream.Write(trailer);
                    stream.Flush(true);
                }
                // Windows 上活动 mmap 视图会阻止 File.Move(overwrite) 替换目标文件，
                // 必须先释放映射；覆盖完成后按新布局重建映射并回填 map 条目偏移。
                ReleaseMapping();
                File.Move(pending,_path,true);owned=false;_dirty=false;
                RemapAfterFlush(newOffsets);
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){ }
            finally{if(owned){try{File.Delete(pending);}catch(IOException){}catch(UnauthorizedAccessException){}}guard?.Dispose();}
        }
    }
    public void Dispose(){lock(_gate){_disposed=true;ReleaseMapping();_entries.Clear();_bytes=0;}}
}
