// Synthetic mirror of the mono-nx SDK System.Diagnostics.Process.dll "unsupported OS" placeholder:
// Process, ProcessStartInfo and ProcessPriorityClass with the same names, base type and stub members
// (every member throws PlatformNotSupportedException).
using System;
using System.IO;

namespace System.ComponentModel
{
    public class Component : IDisposable
    {
        public void Dispose()
        {
            Dispose(true);
        }

        protected virtual void Dispose(bool disposing)
        {
        }
    }
}

namespace System.Diagnostics
{
    public enum ProcessPriorityClass
    {
        Normal = 0x20,
        Idle = 0x40,
        High = 0x80,
        RealTime = 0x100,
        BelowNormal = 0x4000,
        AboveNormal = 0x8000,
    }

    public sealed class ProcessStartInfo
    {
        public ProcessStartInfo()
        {
            throw new PlatformNotSupportedException("Process is not supported on this platform.");
        }

        public ProcessStartInfo(string fileName)
        {
            throw new PlatformNotSupportedException("Process is not supported on this platform.");
        }

        public ProcessStartInfo(string fileName, string arguments)
        {
            throw new PlatformNotSupportedException("Process is not supported on this platform.");
        }

        public string FileName
        {
            set => throw new PlatformNotSupportedException("Process is not supported on this platform.");
        }

        public string Arguments
        {
            set => throw new PlatformNotSupportedException("Process is not supported on this platform.");
        }

        public bool UseShellExecute
        {
            set => throw new PlatformNotSupportedException("Process is not supported on this platform.");
        }
    }

    public class Process : System.ComponentModel.Component
    {
        public Process()
        {
            throw new PlatformNotSupportedException("Process is not supported on this platform.");
        }

        public static Process GetCurrentProcess()
        {
            throw new PlatformNotSupportedException("Process is not supported on this platform.");
        }

        public IntPtr Handle => throw new PlatformNotSupportedException("Process is not supported on this platform.");

        public long WorkingSet64 => throw new PlatformNotSupportedException("Process is not supported on this platform.");

        public long PrivateMemorySize64 => throw new PlatformNotSupportedException("Process is not supported on this platform.");

        public ProcessPriorityClass PriorityClass
        {
            get => throw new PlatformNotSupportedException("Process is not supported on this platform.");
            set => throw new PlatformNotSupportedException("Process is not supported on this platform.");
        }

        public IntPtr ProcessorAffinity
        {
            get => throw new PlatformNotSupportedException("Process is not supported on this platform.");
            set => throw new PlatformNotSupportedException("Process is not supported on this platform.");
        }

        public ProcessStartInfo StartInfo
        {
            set => throw new PlatformNotSupportedException("Process is not supported on this platform.");
        }

        public StreamReader StandardOutput => throw new PlatformNotSupportedException("Process is not supported on this platform.");

        public StreamWriter StandardInput => throw new PlatformNotSupportedException("Process is not supported on this platform.");

        public bool Start()
        {
            throw new PlatformNotSupportedException("Process is not supported on this platform.");
        }

        public static Process Start(ProcessStartInfo startInfo)
        {
            throw new PlatformNotSupportedException("Process is not supported on this platform.");
        }

        public void Kill()
        {
            throw new PlatformNotSupportedException("Process is not supported on this platform.");
        }

        public void Kill(bool entireProcessTree)
        {
            throw new PlatformNotSupportedException("Process is not supported on this platform.");
        }

        public void Close()
        {
            throw new PlatformNotSupportedException("Process is not supported on this platform.");
        }

        public void WaitForExit()
        {
            throw new PlatformNotSupportedException("Process is not supported on this platform.");
        }

        public bool WaitForExit(int milliseconds)
        {
            throw new PlatformNotSupportedException("Process is not supported on this platform.");
        }

        public override string ToString()
        {
            throw new PlatformNotSupportedException("Process is not supported on this platform.");
        }
    }
}
