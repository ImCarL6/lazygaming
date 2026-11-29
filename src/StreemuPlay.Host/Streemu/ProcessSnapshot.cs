using System.Runtime.InteropServices;

namespace StreemuPlay;

public readonly record struct ProcessEntry(int Pid, int ParentPid, string Name);

public interface IProcessSource { IReadOnlyList<ProcessEntry> Snapshot(); }

// Lista de processos com pai em uma chamada só (Toolhelp), sem WMI: barata o bastante para o laço de 2 s.
public sealed class ToolhelpProcessSource : IProcessSource
{
    const uint SnapProcess = 2;
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ProcessEntry32 {
        public uint Size, Usage, ProcessId; public nint DefaultHeapId; public uint ModuleId, Threads, ParentProcessId; public int PriorityClassBase; public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }
    [DllImport("kernel32.dll", SetLastError = true)] static extern nint CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool Process32FirstW(nint snapshot, ref ProcessEntry32 entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool Process32NextW(nint snapshot, ref ProcessEntry32 entry);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);

    public IReadOnlyList<ProcessEntry> Snapshot() {
        var list = new List<ProcessEntry>();
        var snapshot = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snapshot == -1 || snapshot == 0) return list;
        try {
            var entry = new ProcessEntry32 { Size = (uint)Marshal.SizeOf<ProcessEntry32>() };
            for (bool more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry))
                list.Add(new((int)entry.ProcessId, (int)entry.ParentProcessId, entry.ExeFile));
        } finally { CloseHandle(snapshot); }
        return list;
    }
}
