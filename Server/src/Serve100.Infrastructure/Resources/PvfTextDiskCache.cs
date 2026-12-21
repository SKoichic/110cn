using System.Buffers;
using System.Buffers.Binary;
using System.IO.MemoryMappedFiles;
using System.Text;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// Persistent text cache for one PVF identity.
///
/// The cache is an append-only length-prefixed file rather than one file per
/// PVF entry. A PVF contains tens of thousands of small text resources; a
/// directory with one file per entry makes the next startup spend more time in
/// filesystem metadata and antivirus scans than in PVF decoding. The existing
/// file is memory-mapped and only requested records are materialized, so a
/// multi-hundred-MB text mirror never becomes a managed heap allocation.
/// </summary>
internal sealed class PvfTextDiskCache : IDisposable
{
    private static readonly byte[] Header = "S9A1PVFTEXT2\0"u8.ToArray();
    private const int RecordHeaderBytes = 8;
    private const int MaximumFileBytes = 512 * 1024 * 1024;
    private const int MaximumRecordBytes = 8 * 1024 * 1024;
    private const int MaximumRecords = 1024 * 1024;
    private const int MaximumRecentCharacters = 8 * 1024 * 1024;
    private const int MaximumRecentEntries = 16 * 1024;

    private readonly record struct Record(int Offset, int ByteLength, string? Text = null);

    private readonly object _gate = new();
    private readonly string _path;
    private Dictionary<int, Record> _records = new();
    // 旧实现把整份文本镜像读进 _snapshot（运行目录实测可达 512MB 常驻堆）。
    // 改为 mmap 视图 + 按 offset 切片：只有被请求的记录才短暂进入 rented buffer。
    private MemoryMappedFile? _mapped;
    private MemoryMappedViewAccessor? _view;
    private long _mappedLength;
    private FileStream? _append;
    private int _recordCount;
    private int _recentCharacters;
    private int _recentEntries;
    private int _pendingWrites;
    private bool _loaded;
    private bool _canAppend;
    private bool _disposed;

    public PvfTextDiskCache(string cacheDirectory, string sourceSha256) =>
        _path = Path.Combine(cacheDirectory, "pvf-text-v2", sourceSha256.ToUpperInvariant() + ".bin");

    internal void WarmUp()
    {
        lock (_gate)
        {
            if (!_disposed) EnsureLoaded();
        }
    }

    public bool TryRead(int index, int maximumCharacters, out string text)
    {
        lock (_gate)
        {
            text = "";
            if (index < 0 || maximumCharacters < 0 || _disposed) return false;
            EnsureLoaded();
            if (!_records.TryGetValue(index, out var record)) return false;
            if (record.Text is { } written)
            {
                if (written.Length > maximumCharacters) return false;
                text = written;
                return true;
            }
            if (record.Offset < 0 || _view is null) return false;
            if (record.ByteLength == 0) return true;
            byte[] rented = ArrayPool<byte>.Shared.Rent(record.ByteLength);
            try
            {
                _view.ReadArray(record.Offset, rented, 0, record.ByteLength);
                var bytes = rented.AsSpan(0, record.ByteLength);
                if (bytes.Length > maximumCharacters && Encoding.UTF8.GetCharCount(bytes) > maximumCharacters)
                    return false;
                text = Encoding.UTF8.GetString(bytes);
                return true;
            }
            finally { ArrayPool<byte>.Shared.Return(rented); }
        }
    }

    public void TryWrite(int index, string text, int maximumCharacters)
    {
        if (index < 0 || text.Length > maximumCharacters || text.Length > MaximumRecordBytes) return;
        lock (_gate)
        {
            if (_disposed) return;
            try
            {
                EnsureLoaded();
                if (!_canAppend || _recordCount >= MaximumRecords || _records.ContainsKey(index)) return;
                int byteLength = Encoding.UTF8.GetByteCount(text);
                long position = _append?.Position ?? Math.Max(_mappedLength, Header.Length);
                if (byteLength > MaximumRecordBytes || position + RecordHeaderBytes + byteLength > MaximumFileBytes)
                    return;
                if (!EnsureAppendStream())
                {
                    _canAppend = false;
                    return;
                }
                byte[] bytes = GC.AllocateUninitializedArray<byte>(byteLength);
                Encoding.UTF8.GetBytes(text.AsSpan(), bytes);
                Span<byte> record = stackalloc byte[RecordHeaderBytes];
                BinaryPrimitives.WriteInt32LittleEndian(record, index);
                BinaryPrimitives.WriteInt32LittleEndian(record[4..], byteLength);
                _append!.Write(record);
                _append.Write(bytes);
                _recordCount++;
                // Retain a bounded set of writes until the next open. The provider
                // already keeps a bounded LRU of recently used decoded text.
                string? retained = null;
                if (_recentEntries < MaximumRecentEntries && text.Length <= MaximumRecentCharacters - _recentCharacters)
                {
                    _recentEntries++;
                    _recentCharacters += text.Length;
                    retained = text;
                }
                _records.Add(index, new(-1, 0, retained));
                // Flush in bounded batches. Flushing every tiny PVF entry
                // turns one sequential cache file into thousands of small
                // kernel writes and defeats the single-file layout.
                if (++_pendingWrites >= 256)
                {
                    _append.Flush(flushToDisk: false);
                    _pendingWrites = 0;
                }
            }
            catch (IOException) { _canAppend = false; }
            catch (UnauthorizedAccessException) { _canAppend = false; }
        }
    }

    private void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        FileStream? stream = null;
        MemoryMappedFile? mapped = null;
        MemoryMappedViewAccessor? view = null;
        try
        {
            if (!File.Exists(_path))
            {
                _canAppend = true;
                return;
            }
            stream = new FileStream(_path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.RandomAccess);
            long length = stream.Length;
            if (length == 0)
            {
                _canAppend = true;
                return;
            }
            if (length < Header.Length || length > MaximumFileBytes) return;
            Span<byte> header = stackalloc byte[Header.Length];
            stream.ReadExactly(header);
            if (!header.SequenceEqual(Header)) return;

            // leaveOpen:false —— mmap 接管 stream 句柄并长期持有。
            // 成功后把局部变量置空，避免 finally 重复释放底层句柄。
            mapped = MemoryMappedFile.CreateFromFile(stream, mapName: null, capacity: 0,
                MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: false);
            stream = null;
            view = mapped.CreateViewAccessor(0, length, MemoryMappedFileAccess.Read);
            _mapped = mapped;
            _view = view;
            _mappedLength = length;
            var accessor = view;
            mapped = null;
            view = null;

            int offset = Header.Length;
            while (_mappedLength - offset >= RecordHeaderBytes && _recordCount < MaximumRecords)
            {
                int index = accessor.ReadInt32(offset);
                int byteLength = accessor.ReadInt32(offset + 4L);
                int body = offset + RecordHeaderBytes;
                if (index < 0 || byteLength < 0 || byteLength > MaximumRecordBytes ||
                    _mappedLength - body < byteLength) break;
                _records[index] = new(body, byteLength);
                _recordCount++;
                offset = body + byteLength;
            }
            // Never append behind an incomplete record that could consume the new bytes.
            _canAppend = offset == _mappedLength;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (ArgumentException) { }
        catch (NotSupportedException) { }
        finally
        {
            if (view != null) { try { view.Dispose(); } catch { } }
            if (mapped != null) { try { mapped.Dispose(); } catch { } }
            if (stream != null) { try { stream.Dispose(); } catch { } }
        }
    }

    private bool EnsureAppendStream()
    {
        if (_append is not null) return true;
        string? parent = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        // mmap 句柄以 FileShare.ReadWrite|Delete 打开，与这里的 ReadWrite/Read 组合兼容。
        _append = new FileStream(_path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read,
            64 * 1024, FileOptions.SequentialScan);
        if (_append.Length != _mappedLength)
        {
            _append.Dispose();
            _append = null;
            return false;
        }
        if (_mappedLength == 0)
        {
            _append.Write(Header);
            _append.Flush(flushToDisk: false);
        }
        else _append.Position = _mappedLength;
        return true;
    }

    public void Dispose() => ReleaseSnapshot();

    internal long ReleaseSnapshot()
    {
        lock (_gate)
        {
            if (_disposed) return 0;
            _disposed = true;
            long bytes = _snapshot.LongLength;
            try { _append?.Dispose(); } catch (IOException) { }
            _append = null;
            var view = _view;
            _view = null;
            if (view != null) { try { view.Dispose(); } catch { } }
            var mapped = _mapped;
            _mapped = null;
            if (mapped != null) { try { mapped.Dispose(); } catch { } }
            _mappedLength = 0;
            _records = new();
            return bytes;
        }
    }
}
