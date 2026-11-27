using System;
using System.Runtime.InteropServices;

namespace AmbilightEngine.Core.Effects
{
    /// <summary>
    /// Monitoruje obciążenie cieplne systemu (Win32 GetSystemTimes) w zakresie 0.0 (spoczynek) .. 1.0 (pełne obciążenie)
    /// bez potrzeby uprawnień administratora ani zewnętrznych sterowników.
    /// </summary>
    public sealed class SystemThermalMonitor
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct FileTime
        {
            public uint LowDateTime;
            public uint HighDateTime;

            public ulong ToUInt64() => ((ulong)HighDateTime << 32) | LowDateTime;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemTimes(out FileTime idleTime, out FileTime kernelTime, out FileTime userTime);

        private ulong prevIdle;
        private ulong prevKernel;
        private ulong prevUser;
        private bool hasPrevTimes;
        private float smoothedLoad = 0.15f;
        private long lastSampleTickMs;

        public float NormalizedHeat { get; private set; } = 0.20f;

        public void SampleIfDue()
        {
            long now = Environment.TickCount64;
            if (now - lastSampleTickMs < 400)
            {
                return;
            }

            lastSampleTickMs = now;
            float load = SampleCpuLoad();
            smoothedLoad = smoothedLoad * 0.72f + load * 0.28f;
            NormalizedHeat = Math.Clamp(smoothedLoad, 0f, 1f);
        }

        private float SampleCpuLoad()
        {
            if (!GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user))
            {
                return smoothedLoad;
            }

            ulong i = idle.ToUInt64();
            ulong k = kernel.ToUInt64();
            ulong u = user.ToUInt64();

            if (!hasPrevTimes)
            {
                prevIdle = i;
                prevKernel = k;
                prevUser = u;
                hasPrevTimes = true;
                return smoothedLoad;
            }

            ulong dIdle = i - prevIdle;
            ulong dKernel = k - prevKernel;
            ulong dUser = u - prevUser;
            prevIdle = i;
            prevKernel = k;
            prevUser = u;

            ulong total = dKernel + dUser;
            if (total == 0)
            {
                return smoothedLoad;
            }

            return Math.Clamp(1.0f - (float)dIdle / total, 0f, 1f);
        }
    }
}
