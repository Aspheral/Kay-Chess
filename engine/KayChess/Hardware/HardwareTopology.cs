using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;

namespace KayChess.Hardware
{
    internal sealed class HardwareTopologySnapshot
    {
        private const int MinimumCpuSetRecordSize = 20;
        private const int MaximumCpuSetBufferBytes = 16 * 1024 * 1024;
        private const int CpuSetInformationType = 0;
        private const byte CpuSetAllocated = 1 << 1;
        private const byte CpuSetAllocatedToTargetProcess = 1 << 2;

        internal const string WindowsCpuSetsSource = "windows-cpu-sets";
        internal const string EnvironmentSource = "environment";

        internal readonly string Source;
        internal readonly int LogicalProcessorCount;
        internal readonly int AvailableLogicalProcessorCount;
        internal readonly int PhysicalCoreCount;
        internal readonly int ProcessorGroupCount;
        internal readonly int NumaNodeCount;
        internal readonly int EfficiencyClassCount;
        internal readonly long TotalPhysicalMemoryMegabytes;

        internal HardwareTopologySnapshot(
            string source,
            int logicalProcessorCount,
            int availableLogicalProcessorCount,
            int physicalCoreCount,
            int processorGroupCount,
            int numaNodeCount,
            int efficiencyClassCount,
            long totalPhysicalMemoryMegabytes = 0)
        {
            if (string.IsNullOrEmpty(source))
                throw new ArgumentException("topology source is required", "source");
            if (logicalProcessorCount < 1)
                throw new ArgumentOutOfRangeException("logicalProcessorCount");
            if (availableLogicalProcessorCount < 1
                || availableLogicalProcessorCount > logicalProcessorCount)
            {
                throw new ArgumentOutOfRangeException("availableLogicalProcessorCount");
            }
            if (physicalCoreCount < 0
                || processorGroupCount < 0
                || numaNodeCount < 0
                || efficiencyClassCount < 0)
            {
                throw new ArgumentOutOfRangeException("topology counts must not be negative");
            }
            if (totalPhysicalMemoryMegabytes < 0)
                throw new ArgumentOutOfRangeException("totalPhysicalMemoryMegabytes");

            Source = source;
            LogicalProcessorCount = logicalProcessorCount;
            AvailableLogicalProcessorCount = availableLogicalProcessorCount;
            PhysicalCoreCount = physicalCoreCount;
            ProcessorGroupCount = processorGroupCount;
            NumaNodeCount = numaNodeCount;
            EfficiencyClassCount = efficiencyClassCount;
            TotalPhysicalMemoryMegabytes = totalPhysicalMemoryMegabytes;
        }

        internal static HardwareTopologySnapshot Capture()
        {
            int environmentLogicalProcessors = Math.Max(1, Environment.ProcessorCount);
            long totalPhysicalMemoryMegabytes = 0;
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                try
                {
                    totalPhysicalMemoryMegabytes = ReadWindowsTotalPhysicalMemoryMegabytes();
                    byte[] cpuSetBuffer;
                    if (TryReadWindowsCpuSets(out cpuSetBuffer))
                    {
                        HardwareTopologySnapshot snapshot;
                        if (TryParseCpuSetBuffer(
                            cpuSetBuffer,
                            environmentLogicalProcessors,
                            out snapshot))
                        {
                            return snapshot.WithTotalPhysicalMemory(
                                totalPhysicalMemoryMegabytes);
                        }
                    }
                }
                catch (Exception)
                {
                    // Topology discovery must never prevent the engine from starting.
                }
            }

            return CreateEnvironmentFallback(
                environmentLogicalProcessors,
                totalPhysicalMemoryMegabytes);
        }

        internal static HardwareTopologySnapshot CreateEnvironmentFallback(
            int environmentLogicalProcessors,
            long totalPhysicalMemoryMegabytes = 0)
        {
            int logicalProcessors = Math.Max(1, environmentLogicalProcessors);
            return new HardwareTopologySnapshot(
                EnvironmentSource,
                logicalProcessors,
                logicalProcessors,
                0,
                0,
                0,
                0,
                totalPhysicalMemoryMegabytes);
        }

        internal static bool TryParseCpuSetBuffer(
            byte[] buffer,
            int environmentLogicalProcessors,
            out HardwareTopologySnapshot snapshot)
        {
            snapshot = null;
            if (buffer == null || buffer.Length < 8)
                return false;

            HashSet<uint> cpuSetIds = new HashSet<uint>();
            HashSet<int> cores = new HashSet<int>();
            HashSet<int> groups = new HashSet<int>();
            HashSet<int> numaNodes = new HashSet<int>();
            HashSet<int> efficiencyClasses = new HashSet<int>();
            int availableCpuSets = 0;
            int offset = 0;

            while (offset < buffer.Length)
            {
                if (buffer.Length - offset < 8)
                    return false;

                uint unsignedSize = ReadUInt32(buffer, offset);
                if (unsignedSize < 8 || unsignedSize > int.MaxValue)
                    return false;
                int size = (int)unsignedSize;
                if (size > buffer.Length - offset)
                    return false;

                int type = unchecked((int)ReadUInt32(buffer, offset + 4));
                if (type == CpuSetInformationType)
                {
                    if (size < MinimumCpuSetRecordSize)
                        return false;

                    uint id = ReadUInt32(buffer, offset + 8);
                    if (cpuSetIds.Add(id))
                    {
                        int group = ReadUInt16(buffer, offset + 12);
                        int core = buffer[offset + 15];
                        int numaNode = buffer[offset + 17];
                        int efficiencyClass = buffer[offset + 18];
                        byte flags = buffer[offset + 19];

                        groups.Add(group);
                        cores.Add((group << 8) | core);
                        numaNodes.Add((group << 8) | numaNode);
                        efficiencyClasses.Add(efficiencyClass);

                        bool allocated = (flags & CpuSetAllocated) != 0;
                        bool allocatedToThisProcess =
                            (flags & CpuSetAllocatedToTargetProcess) != 0;
                        if (!allocated || allocatedToThisProcess)
                            ++availableCpuSets;
                    }
                }

                offset += size;
            }

            if (cpuSetIds.Count == 0)
                return false;

            if (availableCpuSets == 0)
                availableCpuSets = cpuSetIds.Count;
            int runtimeBudget = Math.Max(1, environmentLogicalProcessors);
            int availableLogicalProcessors = Math.Min(availableCpuSets, runtimeBudget);
            snapshot = new HardwareTopologySnapshot(
                WindowsCpuSetsSource,
                cpuSetIds.Count,
                availableLogicalProcessors,
                cores.Count,
                groups.Count,
                numaNodes.Count,
                efficiencyClasses.Count);
            return true;
        }

        internal string ToUciFields()
        {
            return "source " + Source
                + " logical " + LogicalProcessorCount.ToString(CultureInfo.InvariantCulture)
                + " available " + AvailableLogicalProcessorCount.ToString(CultureInfo.InvariantCulture)
                + " physical " + PhysicalCoreCount.ToString(CultureInfo.InvariantCulture)
                + " groups " + ProcessorGroupCount.ToString(CultureInfo.InvariantCulture)
                + " numa " + NumaNodeCount.ToString(CultureInfo.InvariantCulture)
                + " efficiency-classes " + EfficiencyClassCount.ToString(CultureInfo.InvariantCulture)
                + " memory-mib " + TotalPhysicalMemoryMegabytes.ToString(CultureInfo.InvariantCulture);
        }

        private HardwareTopologySnapshot WithTotalPhysicalMemory(long memoryMegabytes)
        {
            return new HardwareTopologySnapshot(
                Source,
                LogicalProcessorCount,
                AvailableLogicalProcessorCount,
                PhysicalCoreCount,
                ProcessorGroupCount,
                NumaNodeCount,
                EfficiencyClassCount,
                memoryMegabytes);
        }

        private static long ReadWindowsTotalPhysicalMemoryMegabytes()
        {
            MemoryStatusEx memory = new MemoryStatusEx();
            memory.Length = (uint)Marshal.SizeOf(typeof(MemoryStatusEx));
            if (!GlobalMemoryStatusEx(ref memory))
                return 0;
            return (long)(memory.TotalPhysicalBytes / (1024UL * 1024UL));
        }

        private static bool TryReadWindowsCpuSets(out byte[] buffer)
        {
            buffer = null;
            uint requiredLength;
            GetSystemCpuSetInformation(
                IntPtr.Zero,
                0,
                out requiredLength,
                GetCurrentProcess(),
                0);
            if (requiredLength < 8 || requiredLength > MaximumCpuSetBufferBytes)
                return false;

            for (int attempt = 0; attempt < 2; ++attempt)
            {
                IntPtr nativeBuffer = Marshal.AllocHGlobal((int)requiredLength);
                try
                {
                    uint returnedLength;
                    if (GetSystemCpuSetInformation(
                        nativeBuffer,
                        requiredLength,
                        out returnedLength,
                        GetCurrentProcess(),
                        0))
                    {
                        if (returnedLength < 8 || returnedLength > requiredLength)
                            return false;
                        byte[] managedBuffer = new byte[(int)returnedLength];
                        Marshal.Copy(nativeBuffer, managedBuffer, 0, managedBuffer.Length);
                        buffer = managedBuffer;
                        return true;
                    }

                    if (returnedLength <= requiredLength
                        || returnedLength > MaximumCpuSetBufferBytes)
                    {
                        return false;
                    }
                    requiredLength = returnedLength;
                }
                finally
                {
                    Marshal.FreeHGlobal(nativeBuffer);
                }
            }
            return false;
        }

        private static uint ReadUInt32(byte[] buffer, int offset)
        {
            return (uint)(buffer[offset]
                | (buffer[offset + 1] << 8)
                | (buffer[offset + 2] << 16)
                | (buffer[offset + 3] << 24));
        }

        private static int ReadUInt16(byte[] buffer, int offset)
        {
            return buffer[offset] | (buffer[offset + 1] << 8);
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemCpuSetInformation(
            IntPtr information,
            uint bufferLength,
            out uint returnedLength,
            IntPtr process,
            uint flags);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatusEx
        {
            internal uint Length;
            internal uint MemoryLoad;
            internal ulong TotalPhysicalBytes;
            internal ulong AvailablePhysicalBytes;
            internal ulong TotalPageFileBytes;
            internal ulong AvailablePageFileBytes;
            internal ulong TotalVirtualBytes;
            internal ulong AvailableVirtualBytes;
            internal ulong AvailableExtendedVirtualBytes;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx memoryStatus);
    }

    internal sealed class HardwareProfile
    {
        internal readonly int Threads;
        internal readonly int HashMegabytes;

        internal HardwareProfile(int threads, int hashMegabytes)
        {
            Threads = threads;
            HashMegabytes = hashMegabytes;
        }
    }

    internal static class HardwareProfilePolicy
    {
        internal const string Version = "hardware-profile-v1";
        internal const int MaximumThreads = 32;
        internal const int MinimumHashMegabytes = 1;
        internal const int MaximumHashMegabytes = 512;
        internal const int HashMegabytesPerThread = 32;

        internal static HardwareProfile Select(HardwareTopologySnapshot topology)
        {
            if (topology == null)
                throw new ArgumentNullException("topology");

            int threads = Clamp(
                topology.AvailableLogicalProcessorCount,
                1,
                MaximumThreads);
            long maximumHash = Math.Min(
                (long)threads * HashMegabytesPerThread,
                MaximumHashMegabytes);
            if (topology.TotalPhysicalMemoryMegabytes > 0)
            {
                maximumHash = Math.Min(
                    maximumHash,
                    topology.TotalPhysicalMemoryMegabytes / 16);
            }
            int hashMegabytes = LargestPowerOfTwoAtMost((int)Math.Max(
                MinimumHashMegabytes,
                maximumHash));
            return new HardwareProfile(threads, hashMegabytes);
        }

        private static int LargestPowerOfTwoAtMost(int value)
        {
            int result = 1;
            while (result <= value / 2)
                result *= 2;
            return result;
        }

        private static int Clamp(int value, int minimum, int maximum)
        {
            return value < minimum ? minimum : (value > maximum ? maximum : value);
        }
    }
}
