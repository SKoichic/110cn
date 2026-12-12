using System.Buffers.Binary;
using System.Collections;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;

namespace S9A1.LauncherUI;

/// <summary>
/// 110CN 零注入 TCLS 共享内存客户端启动器（与 CloudLauncher/UI110 字节布局 1:1 对齐）。
/// </summary>
internal static class Local110ClientLauncher
{
    public const int MappingSize = 0x80000;
    public const int NativeTokenLength = 16;

    public static byte[] BuildSharedMemoryPayload(uint pid, string executablePath, string channelHost, int channelPort, uint uin, ReadOnlySpan<byte> token16)
    {
        if (pid == 0) throw new ArgumentOutOfRangeException(nameof(pid));
        if (string.IsNullOrWhiteSpace(executablePath)) throw new ArgumentException("客户端路径不能为空。", nameof(executablePath));
        if (string.IsNullOrWhiteSpace(channelHost)) throw new ArgumentException("频道地址不能为空。", nameof(channelHost));
        if (channelPort is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(channelPort));
        if (uin == 0) throw new ArgumentOutOfRangeException(nameof(uin));
        if (token16.Length != NativeTokenLength) throw new ArgumentException("票据必须为 16 字节。", nameof(token16));

        byte[] data = new byte[MappingSize];
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0, 4), 64u);
        int cursor = 4 + 64 * 4;

        void AppendRecord(int slotOffset, ReadOnlySpan<byte> payload)
        {
            int size = payload.Length;
            if (cursor + 4 + size > data.Length)
                throw new InvalidOperationException("TCLS 共享内存溢出。");
            int start = cursor;
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(slotOffset, 4), (uint)start);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(start, 4), (uint)size);
            payload.CopyTo(data.AsSpan(start + 4, size));
            cursor += 4 + size;
        }

        void AppendScalar(int slotOffset, uint value)
        {
            Span<byte> buf = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(buf, value);
            AppendRecord(slotOffset, buf);
        }

        AppendScalar(2 * 4, uin);
        AppendRecord(3 * 4, [NativeTokenLength]);
        AppendRecord(4 * 4, token16);
        AppendRecord(5 * 4, new byte[16]);
        AppendScalar(6 * 4, 0u);
        AppendScalar(17 * 4, 1u);
        AppendScalar(18 * 4, 1u);

        int processDirectory = cursor;
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20 * 4, 4), (uint)processDirectory);
        cursor += 20 * 4;

        int processTable = cursor;
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(processDirectory, 4), (uint)processTable);
        cursor += 16 * 4;

        AppendRecord(processTable, EncodeUtf16Z(executablePath));
        AppendRecord(processTable + 4, EncodeUtf16Z(channelHost));
        AppendScalar(processTable + 8, (uint)channelPort);
        AppendRecord(processTable + 12, [0, 0]);
        AppendScalar(processTable + 16, pid);

        uint U32(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));
        int identityRecord = checked((int)U32(8));
        int tokenRecord = checked((int)U32(16));
        int processPidRecord = checked((int)U32(checked((int)U32(checked((int)U32(0x50)))) + 0x10));
        if (U32(identityRecord) != 4 || U32(identityRecord + 4) != uin)
            throw new InvalidOperationException("共享内存 UIN 回读校验失败。");
        if (U32(tokenRecord) != NativeTokenLength)
            throw new InvalidOperationException("共享内存票据长度回读校验失败。");
        if (U32(processPidRecord) != 4 || U32(processPidRecord + 4) != pid)
            throw new InvalidOperationException("共享内存 PID 嵌套结构回读校验失败。");

        return data;
    }

    public sealed class LaunchHandle : IDisposable
    {
        public uint ProcessId { get; }
        private nint process;
        private MemoryMappedFile? mapping;

        internal LaunchHandle(uint processId, nint process, MemoryMappedFile mapping)
        {
            ProcessId = processId;
            this.process = process;
            this.mapping = mapping;
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref mapping, null)?.Dispose();
            nint handle = Interlocked.Exchange(ref process, nint.Zero);
            if (handle != nint.Zero) CloseHandle(handle);
        }
    }

    public static LaunchHandle Launch(string clientDirectory, string channelHost, int channelPort, uint uin = 1u, byte[]? token16 = null)
    {
        string fullDir = Path.GetFullPath(clientDirectory);
        string executable = Path.Combine(fullDir, "DNF.exe");
        if (!File.Exists(executable))
            throw new FileNotFoundException("未在所选客户端目录找到 DNF.exe。", executable);

        byte[] token = token16 ?? new byte[NativeTokenLength];
        string envBlock = BuildEnvironmentBlock();
        var startupInfo = new STARTUPINFOW { cb = Marshal.SizeOf<STARTUPINFOW>() };
        const uint CreateSuspended = 0x00000004;
        const uint CreateUnicodeEnvironment = 0x00000400;

        nint envPtr = Marshal.StringToHGlobalUni(envBlock);
        PROCESS_INFORMATION procInfo = default;
        MemoryMappedFile? mapping = null;
        bool resumed = false;
        try
        {
            bool created = CreateProcessW(
                executable,
                null,
                nint.Zero,
                nint.Zero,
                false,
                CreateSuspended | CreateUnicodeEnvironment,
                envPtr,
                fullDir,
                ref startupInfo,
                out procInfo);
            if (!created)
            {
                int err = Marshal.GetLastWin32Error();
                throw new IOException($"无法启动 DNF.exe（Win32 错误码 {err}）。");
            }

            uint pid = procInfo.dwProcessId;
            byte[] payload = BuildSharedMemoryPayload(pid, executable, channelHost, channelPort, uin, token);
            mapping = MemoryMappedFile.CreateNew("TCLS_SHAREDMEMEMORY" + pid, MappingSize, MemoryMappedFileAccess.ReadWrite);
            using (var accessor = mapping.CreateViewAccessor(0, MappingSize, MemoryMappedFileAccess.Write))
            {
                accessor.WriteArray(0, payload, 0, payload.Length);
                accessor.Flush();
            }

            if (ResumeThread(procInfo.hThread) == uint.MaxValue)
            {
                int err = Marshal.GetLastWin32Error();
                throw new IOException($"恢复 DNF.exe 主线程失败（Win32 错误码 {err}）。");
            }

            resumed = true;
            var handle = new LaunchHandle(pid, procInfo.hProcess, mapping);
            procInfo.hProcess = nint.Zero;
            mapping = null;
            return handle;
        }
        finally
        {
            Marshal.FreeHGlobal(envPtr);
            if (!resumed && procInfo.hProcess != nint.Zero)
                TerminateProcess(procInfo.hProcess, 1);
            if (procInfo.hThread != nint.Zero) CloseHandle(procInfo.hThread);
            if (procInfo.hProcess != nint.Zero) CloseHandle(procInfo.hProcess);
            mapping?.Dispose();
        }
    }

    public static bool IsClientRunning(string clientDirectory)
    {
        if (string.IsNullOrWhiteSpace(clientDirectory)) return false;
        string targetExe = Path.GetFullPath(Path.Combine(clientDirectory, "DNF.exe"));
        foreach (var proc in Process.GetProcessesByName("DNF"))
        {
            try
            {
                string? path = proc.MainModule?.FileName;
                if (path is not null && Path.GetFullPath(path).Equals(targetExe, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch { }
            finally { proc.Dispose(); }
        }
        return false;
    }

    public static int StopClient(string clientDirectory)
    {
        if (string.IsNullOrWhiteSpace(clientDirectory)) return 0;
        string targetExe = Path.GetFullPath(Path.Combine(clientDirectory, "DNF.exe"));
        int stopped = 0;
        foreach (var proc in Process.GetProcessesByName("DNF"))
        {
            try
            {
                string? path = proc.MainModule?.FileName;
                if (path is not null && Path.GetFullPath(path).Equals(targetExe, StringComparison.OrdinalIgnoreCase))
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(5000);
                    stopped++;
                }
            }
            catch { }
            finally { proc.Dispose(); }
        }
        return stopped;
    }

    private static byte[] EncodeUtf16Z(string text) => Encoding.Unicode.GetBytes(text + "\0");

    private static string BuildEnvironmentBlock()
    {
        var entries = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            string? key = entry.Key?.ToString();
            string? val = entry.Value?.ToString();
            if (string.IsNullOrEmpty(key) || val is null) continue;
            if (key.Equals("QT110_BAKAL_CLOUD", StringComparison.OrdinalIgnoreCase)
                || key.Equals("QT110_BAKAL_FLIP_TEST", StringComparison.OrdinalIgnoreCase))
                continue;
            entries[key] = val;
        }
        entries["__COMPAT_LAYER"] = "RunAsInvoker";
        var sb = new StringBuilder();
        foreach (var kv in entries)
            sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
        sb.Append('\0');
        return sb.ToString();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFOW
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public nint lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public nint hProcess, hThread;
        public uint dwProcessId, dwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(
        string? lpApplicationName, string? lpCommandLine, nint lpProcessAttributes, nint lpThreadAttributes,
        bool bInheritHandles, uint dwCreationFlags, nint lpEnvironment, string? lpCurrentDirectory,
        ref STARTUPINFOW lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(nint hThread);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(nint hProcess, uint uExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint hObject);
}
