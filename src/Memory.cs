// Memory access layer for the Attax PPT adapter.
//
// Mirrors Hoiko's MemoryReader (Hoiko.all.cs 5123-5199): locate the game
// window, OpenProcess(PROCESS_ALL_ACCESS), take MainModule.BaseAddress,
// then raw ReadProcessMemory reads where a failed read yields 0.
// The IMemoryReader seam exists so the recognition pipeline can be unit
// tested against a synthetic address space (FakeMemoryReader) on any OS.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AttaxPpt
{
    public interface IMemoryReader
    {
        long BaseAddress { get; }
        bool CheckProcess();
        int ReadByte(long address);
        int ReadInt32(long address);
        long ReadInt64(long address);
    }

    public sealed class Win32MemoryReader : IMemoryReader
    {
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowW(string lpClassName, string lpWindowName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, int bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern int ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, int dwSize, out IntPtr lpNumberOfBytesRead);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern int CloseHandle(IntPtr hObject);

        private const uint PROCESS_ALL_ACCESS = 0x1FFFFF;

        private readonly string _processName;
        private IntPtr _handle = IntPtr.Zero;
        private long _baseAddress;

        public Win32MemoryReader(string processName)
        {
            _processName = processName;
        }

        public long BaseAddress { get { return _baseAddress; } }

        // Hoiko MemoryReader.CheckProcess: window gone -> drop handle, false.
        // No handle yet -> find process by name, open it, cache module base.
        public bool CheckProcess()
        {
            if (FindWindowW(null, _processName) == IntPtr.Zero)
            {
                if (_handle != IntPtr.Zero)
                {
                    CloseHandle(_handle);
                    _handle = IntPtr.Zero;
                    _baseAddress = 0;
                }
                return false;
            }
            if (_handle == IntPtr.Zero)
            {
                Process[] procs = Process.GetProcessesByName(_processName);
                if (procs.Length == 0) return false;
                _handle = OpenProcess(PROCESS_ALL_ACCESS, 0, (uint)procs[0].Id);
                if (_handle == IntPtr.Zero) return false;
                _baseAddress = procs[0].MainModule.BaseAddress.ToInt64();
            }
            return true;
        }

        private bool Read(long address, byte[] buf)
        {
            if (_handle == IntPtr.Zero) return false;
            IntPtr read;
            return ReadProcessMemory(_handle, new IntPtr(address), buf, buf.Length, out read) != 0;
        }

        public int ReadByte(long address)
        {
            var b = new byte[1];
            return Read(address, b) ? b[0] : 0;
        }

        public int ReadInt32(long address)
        {
            var b = new byte[4];
            return Read(address, b) ? BitConverter.ToInt32(b, 0) : 0;
        }

        public long ReadInt64(long address)
        {
            var b = new byte[8];
            return Read(address, b) ? BitConverter.ToInt64(b, 0) : 0;
        }
    }

    // Sparse synthetic address space for tests. Unwritten bytes read as 0,
    // exactly like a failed/zero page read in the real reader.
    public sealed class FakeMemoryReader : IMemoryReader
    {
        private readonly Dictionary<long, byte> _mem = new Dictionary<long, byte>();

        public FakeMemoryReader(long baseAddress) { BaseAddress = baseAddress; }

        public long BaseAddress { get; private set; }
        public bool Present = true;

        public bool CheckProcess() { return Present; }

        public void SetByte(long address, int v) { _mem[address] = (byte)v; }

        public void SetInt32(long address, int v)
        {
            var b = BitConverter.GetBytes(v);
            for (int i = 0; i < 4; i++) _mem[address + i] = b[i];
        }

        public void SetInt64(long address, long v)
        {
            var b = BitConverter.GetBytes(v);
            for (int i = 0; i < 8; i++) _mem[address + i] = b[i];
        }

        public int ReadByte(long address)
        {
            byte v;
            return _mem.TryGetValue(address, out v) ? v : 0;
        }

        public int ReadInt32(long address)
        {
            var b = new byte[4];
            for (int i = 0; i < 4; i++) b[i] = (byte)ReadByte(address + i);
            return BitConverter.ToInt32(b, 0);
        }

        public long ReadInt64(long address)
        {
            var b = new byte[8];
            for (int i = 0; i < 8; i++) b[i] = (byte)ReadByte(address + i);
            return BitConverter.ToInt64(b, 0);
        }
    }
}
