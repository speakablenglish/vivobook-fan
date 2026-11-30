using System;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace VivobookFan
{
    internal sealed class AsusWmiFans : IDisposable
    {
        private const string BiosKey = @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS";
        private const string SensorInstance = @"ACPI\PNP0C14\ITKS_0";
        private const string ControllerInstance = @"ACPI\PNP0C14\ATD_0";
        private static readonly Guid SensorGuid = new Guid("fef38251-8214-4d1f-a98a-71a010ebff7b");
        private static readonly Guid ControllerGuid = new Guid("81323337-7bcf-4c29-a3e6-4384741a9c92");
        private const byte FanGroup = 0x01;
        private const byte FanModeRegister = 0x82;
        private const byte FanIndexRegister = 0x8C;
        private const byte FanDutyRegister = 0x8A;
        private const byte AutomaticMode = 0;
        private const byte ManualMode = 2;

        private IntPtr sensor;
        private IntPtr controller;
        private Mutex manualOwner;
        private bool mustRestore;

        [DllImport("advapi32.dll", ExactSpelling = true)]
        private static extern uint WmiOpenBlock(ref Guid guid, uint access, out IntPtr handle);

        [DllImport("advapi32.dll", ExactSpelling = true)]
        private static extern uint WmiCloseBlock(IntPtr handle);

        [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern uint WmiExecuteMethodW(IntPtr handle, string instance, uint method,
            uint inputSize, byte[] input, ref uint outputSize, [Out] byte[] output);

        internal static bool IsSupportedMachine =>
            String.Equals(Registry.GetValue(BiosKey, "BaseBoardProduct", "") as string,
                "S5507QAD", StringComparison.OrdinalIgnoreCase)
            && String.Equals(Registry.GetValue(BiosKey, "BIOSVersion", "") as string,
                "S5507QAD.368", StringComparison.OrdinalIgnoreCase);

        internal AsusWmiFans()
        {
            if (!IsSupportedMachine)
                throw new AppException(TextId.BiosRequired);

            sensor = Open(SensorGuid);
            try
            {
                controller = Open(ControllerGuid);
                ReadMode();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private static IntPtr Open(Guid guid)
        {
            const uint execute = 0x10;
            uint status = WmiOpenBlock(ref guid, execute, out IntPtr handle);
            if (status != 0)
                throw new AppException(status == 5 ? TextId.AdministratorRequired : TextId.WmiUnavailable,
                    status.ToString(CultureInfo.InvariantCulture), new Win32Exception((int)status));
            return handle;
        }

        private static byte[] Request(IntPtr handle, string instance, uint method, byte[] input)
        {
            var output = new byte[512];
            uint size = (uint)output.Length;
            uint status = WmiExecuteMethodW(handle, instance, method, (uint)input.Length, input, ref size, output);
            if (status != 0)
                throw new AppException(TextId.WmiFailed, status.ToString(CultureInfo.InvariantCulture),
                    new Win32Exception((int)status));
            if (size > output.Length)
                throw new AppException(TextId.WmiResponseSize);
            return output[..(int)size];
        }

        internal (int First, int Second) ReadSpeeds()
        {
            var request = new byte[56];
            BinaryPrimitives.WriteUInt32LittleEndian(request, 0x00800001);
            BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(4), 0x2357);
            byte[] output = Request(sensor, SensorInstance, 2, request);
            return DecodeSpeeds(output);
        }

        internal static (int First, int Second) DecodeSpeeds(ReadOnlySpan<byte> output)
        {
            // S5507QAD.368 puts the two 16-bit tachometer readings in the fourth sensor group.
            if (output.Length != 57)
                throw new AppException(TextId.FanFormat);
            int first = BinaryPrimitives.ReadUInt16LittleEndian(output[24..]);
            int second = BinaryPrimitives.ReadUInt16LittleEndian(output[26..]);
            if (first > 12000 || second > 12000)
                throw new AppException(TextId.FanReadFailed);
            return (first, second);
        }

        private uint ReadMode()
        {
            byte[] output = Request(controller, ControllerInstance, 5, new[] { FanModeRegister, FanGroup });
            if (output.Length != 4)
                throw new AppException(TextId.ModeFormat);
            return BinaryPrimitives.ReadUInt32LittleEndian(output);
        }

        private void WriteRegister(byte address, byte value)
        {
            // ECAT method 4 performs one controller write while holding the firmware's EC mutex.
            byte[] output = Request(controller, ControllerInstance, 4, new[] { value, address, FanGroup });
            if (output.Length != 4 || BinaryPrimitives.ReadUInt32LittleEndian(output) != 0)
                throw new AppException(TextId.WriteNotConfirmed);
        }

        internal void SetManualPercent(int first, int second)
        {
            FanSession.ValidateManualPercent(first, second);

            if (!mustRestore)
            {
                AcquireManual();
                try
                {
                    if (ReadMode() != AutomaticMode)
                        throw new AppException(TextId.ManualAlreadyActive);

                    mustRestore = true;
                    WriteRegister(FanModeRegister, ManualMode);
                    if (ReadMode() != ManualMode)
                        throw new AppException(TextId.ManualNotConfirmed);
                }
                catch
                {
                    if (!mustRestore)
                        ReleaseManual();
                    throw;
                }
            }
            else if (!StillManual())
                throw new AppException(TextId.ManualModeChanged);

            // x1e-ec-tool uses these registers for the selected fan and its 0–255 PWM duty.
            WriteFanPercent(0, first);
            WriteFanPercent(1, second);
        }

        private void WriteFanPercent(byte index, int percent)
        {
            byte duty = (byte)((percent * Byte.MaxValue + 50) / 100);
            WriteRegister(FanIndexRegister, index);
            WriteRegister(FanDutyRegister, duty);
        }

        private void AcquireManual()
        {
            var ownership = new Mutex(false, @"Global\VivobookFan.S5507QAD.Manual");
            try
            {
                if (!ownership.WaitOne(0))
                    throw new AppException(TextId.SessionInUse);
            }
            catch (AbandonedMutexException)
            {
                // Windows granted this worker ownership after the previous worker ended.
            }
            catch
            {
                ownership.Dispose();
                throw;
            }
            manualOwner = ownership;
        }

        private void ReleaseManual()
        {
            if (manualOwner == null)
                return;
            manualOwner.ReleaseMutex();
            manualOwner.Dispose();
            manualOwner = null;
        }

        internal bool StillManual()
        {
            if (!mustRestore)
                return false;
            if (ReadMode() == ManualMode)
                return true;
            mustRestore = false;
            ReleaseManual();
            return false;
        }

        internal void RestoreAutomatic()
        {
            if (!mustRestore)
                return;
            WriteRegister(FanModeRegister, AutomaticMode);
            if (ReadMode() != AutomaticMode)
                throw new AppException(TextId.AutoNotConfirmed);
            mustRestore = false;
            ReleaseManual();
        }

        public void Dispose()
        {
            try { RestoreAutomatic(); }
            finally
            {
                ReleaseManual();
                if (controller != IntPtr.Zero)
                {
                    WmiCloseBlock(controller);
                    controller = IntPtr.Zero;
                }
                if (sensor != IntPtr.Zero)
                {
                    WmiCloseBlock(sensor);
                    sensor = IntPtr.Zero;
                }
            }
        }
    }
}
