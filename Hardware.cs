using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace VivobookFan
{
    internal enum CoolingProfile : uint
    {
        Standard = 0,
        Quiet = 1,
        Performance = 2,
        FullSpeed = 3
    }

    internal sealed class CoolingReading
    {
        internal bool ProfilesAvailable;
        internal int? FanRpm;
        internal double? Temperature;
        internal double? CpuTemperature;
        internal double? GpuTemperature;
        internal double? NpuTemperature;
        internal AppMessage HardwareMessage;
    }

    internal sealed class Hardware
    {
        private const uint Fan1 = 0x00110013;
        private const uint VivobookProfile = 0x00110019;
        private const uint ReadStatus = 0x53545344;
        private const uint SetStatus = 0x53564544;
        private const uint AsusAcpiControl = 0x0022240C;
        private const uint S5507ProfileSignature = 0x0A07000F;
        // S5507QAD.368 exposes the three Oryon cluster sensors as paired ACPI zones.
        // TZ6 points to the Adreno GPU (_SB.GPU0) through its firmware _TZD list.
        private static readonly HashSet<string> S5507CpuZones = new(StringComparer.OrdinalIgnoreCase)
        {
            @"\_SB.TZ0", @"\_SB.TZ1", @"\_SB.TZ2", @"\_SB.TZ3", @"\_SB.TZ4", @"\_SB.TZ5"
        };
        private const string S5507GpuZone = @"\_SB.TZ6";
        // TZ11 targets the Qualcomm NSP0/CDSP thermal device (QCOM0CC3).
        private const string S5507NpuZone = @"\_SB.TZ11";

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(
            string path, uint access, uint share, IntPtr security,
            uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(
            SafeFileHandle handle, uint code, byte[] input, int inputLength,
            [Out] byte[] output, int outputLength, out uint returned, IntPtr overlapped);

        [StructLayout(LayoutKind.Sequential)]
        private struct CounterItem
        {
            internal IntPtr Name;
            internal CounterValue Value;
        }

        [StructLayout(LayoutKind.Explicit, Size = 16)]
        private struct CounterValue
        {
            [FieldOffset(0)] internal uint Status;
            [FieldOffset(8)] internal int LongValue;
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint PdhOpenQueryW(string source, IntPtr data, out IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr data, out IntPtr counter);

        [DllImport("pdh.dll", ExactSpelling = true)]
        private static extern uint PdhCollectQueryData(IntPtr query);

        [DllImport("pdh.dll", ExactSpelling = true)]
        private static extern uint PdhGetFormattedCounterArrayW(
            IntPtr counter, uint format, ref uint bytes, out uint count, IntPtr items);

        [DllImport("pdh.dll", ExactSpelling = true)]
        private static extern uint PdhCloseQuery(IntPtr query);

        private readonly string model;
        private readonly bool hasComponentZones;
        private readonly object controllerLock = new object();

        internal Hardware()
        {
            model = Convert.ToString(Registry.GetValue(
                @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "BaseBoardProduct", ""), CultureInfo.InvariantCulture);
            hasComponentZones = AsusWmiFans.IsSupportedMachine;
        }

        internal string Model => model;

        private bool SupportedModel
        {
            get
            {
                return String.Equals(model, "S5507QAD", StringComparison.OrdinalIgnoreCase)
                    || String.Equals(model, "S5507QA", StringComparison.OrdinalIgnoreCase);
            }
        }

        internal CoolingReading Read()
        {
            var temperatures = ReadWindowsTemperatures(hasComponentZones);
            var reading = new CoolingReading
            {
                Temperature = temperatures.Overall,
                CpuTemperature = temperatures.Cpu,
                GpuTemperature = temperatures.Gpu,
                NpuTemperature = temperatures.Npu
            };
            if (!SupportedModel)
            {
                reading.HardwareMessage = new AppMessage(TextId.SupportedModel);
                return reading;
            }

            try
            {
                using (var handle = OpenController())
                {
                    reading.ProfilesAvailable = Exchange(handle, ReadStatus, VivobookProfile, 0) == S5507ProfileSignature;
                    if (!reading.ProfilesAvailable)
                    {
                        reading.HardwareMessage = new AppMessage(TextId.ProfileFormat);
                        return reading;
                    }

                    // On S5507, ACPI returns 0x00080000 plus the tachometer value in RPM.
                    uint result = Exchange(handle, ReadStatus, Fan1, 0);
                    if ((result >> 16) == 8 && (result & 0xFFFF) <= 12000)
                        reading.FanRpm = (int)(result & 0xFFFF);
                }
            }
            catch (Exception error) when (error is Win32Exception or IOException)
            {
                reading.HardwareMessage = AppMessage.FromException(error);
            }

            return reading;
        }

        internal void Apply(CoolingProfile profile)
        {
            if (!SupportedModel || !Enum.IsDefined(typeof(CoolingProfile), profile))
                throw new AppException(TextId.UnavailableProfile);

            using (var handle = OpenController())
            {
                if (Exchange(handle, ReadStatus, VivobookProfile, 0) != S5507ProfileSignature)
                    throw new AppException(TextId.ProfileFormat);

                uint result = Exchange(handle, SetStatus, VivobookProfile, (uint)profile);
                if (result != 1)
                    throw new AppException(TextId.FirmwareRejected, "0x" + result.ToString("X8", CultureInfo.InvariantCulture));
            }
        }

        private static SafeFileHandle OpenController()
        {
            SafeFileHandle handle = CreateFile(@"\\.\ATKACPI", 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new Win32Exception(error, Localization.Text(null, TextId.DriverUnavailable));
            }

            return handle;
        }

        private uint Exchange(SafeFileHandle handle, uint method, uint id, uint value)
        {
            byte[] input = new byte[16];
            BitConverter.GetBytes(method).CopyTo(input, 0);
            BitConverter.GetBytes(8).CopyTo(input, 4);
            BitConverter.GetBytes(id).CopyTo(input, 8);
            BitConverter.GetBytes(value).CopyTo(input, 12);
            byte[] output = new byte[16];
            uint returned;

            lock (controllerLock)
            {
                if (!DeviceIoControl(handle, AsusAcpiControl, input, input.Length, output, output.Length,
                    out returned, IntPtr.Zero))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), Localization.Text(null, TextId.DriverRejected));
            }
            if (returned < sizeof(uint))
                throw new AppException(TextId.IncompleteResponse);

            return BitConverter.ToUInt32(output, 0);
        }

        internal static double? ReadWindowsTemperature() => ReadWindowsTemperatures(false).Overall;

        private static (double? Overall, double? Cpu, double? Gpu, double? Npu) ReadWindowsTemperatures(bool readComponents)
        {
            const uint formatLong = 0x100;
            const uint moreData = 0x800007D2;
            const string counterPath = @"\Thermal Zone Information(*)\High Precision Temperature";
            IntPtr query;
            if (PdhOpenQueryW(null, IntPtr.Zero, out query) != 0)
                return default;

            try
            {
                IntPtr counter;
                if (PdhAddEnglishCounterW(query, counterPath, IntPtr.Zero, out counter) != 0 || PdhCollectQueryData(query) != 0)
                    return default;

                uint size = 0;
                uint count;
                if (PdhGetFormattedCounterArrayW(counter, formatLong, ref size, out count, IntPtr.Zero) != moreData
                    || size == 0 || size > 1024 * 1024)
                    return default;

                IntPtr buffer = Marshal.AllocHGlobal((int)size);
                try
                {
                    if (PdhGetFormattedCounterArrayW(counter, formatLong, ref size, out count, buffer) != 0)
                        return default;

                    int warmest = 0;
                    int cpu = 0;
                    int gpu = 0;
                    int npu = 0;
                    int stride = Marshal.SizeOf<CounterItem>();
                    for (int index = 0; index < count; index++)
                    {
                        var item = Marshal.PtrToStructure<CounterItem>(IntPtr.Add(buffer, index * stride));
                        int value = item.Value.LongValue;
                        if (item.Value.Status > 1 || value is < 2332 or > 4232)
                            continue;
                        warmest = Math.Max(warmest, value);
                        if (!readComponents)
                            continue;
                        string zone = Marshal.PtrToStringUni(item.Name);
                        if (S5507CpuZones.Contains(zone))
                            cpu = Math.Max(cpu, value);
                        else if (String.Equals(zone, S5507GpuZone, StringComparison.OrdinalIgnoreCase))
                            gpu = value;
                        else if (String.Equals(zone, S5507NpuZone, StringComparison.OrdinalIgnoreCase))
                            npu = value;
                    }
                    return (ToCelsius(warmest), ToCelsius(cpu), ToCelsius(gpu), ToCelsius(npu));
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            finally { PdhCloseQuery(query); }
        }

        private static double? ToCelsius(int deciKelvin) =>
            deciKelvin == 0 ? null : deciKelvin / 10.0 - 273.15;
    }
}
