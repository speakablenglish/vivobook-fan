using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace VivobookFan
{
    internal enum FanCommand : byte
    {
        Read = 0,
        SetManual = 1,
        Auto = 4
    }

    internal sealed class FanReport
    {
        internal int Count = -1;
        internal int First = -1;
        internal int Second = -1;
        internal int FirstPercent = -1;
        internal int SecondPercent = -1;
        internal AppMessage Message;

        internal bool Manual => FirstPercent >= 0 && SecondPercent >= 0;

        internal bool Available
        {
            get { return Count == 2 && First >= 0 && Second >= 0; }
        }
    }

    internal sealed class FanSession : IDisposable
    {
        internal const int MinimumLeftPercent = 20;
        internal const int MinimumRightPercent = 25;
        internal const int MaximumPercent = 100;
        private const double ReturnToAutomaticTemperature = 85;
        private readonly NamedPipeServerStream pipe;
        private readonly object requestLock = new object();

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool GetNamedPipeClientProcessId(SafePipeHandle handle, out uint processId);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool GetNamedPipeServerProcessId(SafePipeHandle handle, out uint processId);

        private FanSession(NamedPipeServerStream pipe)
        {
            this.pipe = pipe;
        }

        private static string PipeName(string token)
        {
            Guid id;
            if (!Guid.TryParseExact(token, "N", out id))
                throw new AppException(TextId.InvalidSession);
            return "VivobookFan-" + id.ToString("N");
        }

        internal static FanSession Connect(bool elevated)
        {
            if (!AsusWmiFans.IsSupportedMachine)
                throw new AppException(TextId.BiosRequired);

            string token = Guid.NewGuid().ToString("N");
            var access = new PipeSecurity();
            using (var identity = WindowsIdentity.GetCurrent())
                access.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            if (elevated)
                access.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                    PipeAccessRights.ReadWrite, AccessControlType.Allow));
            access.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
                PipeAccessRights.FullControl, AccessControlType.Deny));
            var pipe = NamedPipeServerStreamAcl.Create(PipeName(token), PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 1024, 1024, access);

            try
            {
                Task connection = Task.Factory.FromAsync(pipe.BeginWaitForConnection, pipe.EndWaitForConnection, null);
                var start = new ProcessStartInfo
                {
                    FileName = Environment.ProcessPath,
                    WorkingDirectory = Environment.SystemDirectory,
                    Arguments = "--fan-worker " + token + " " + Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
                    UseShellExecute = elevated,
                    Verb = elevated ? "runas" : "",
                    WindowStyle = ProcessWindowStyle.Hidden,
                    CreateNoWindow = !elevated
                };
                using (Process helper = Process.Start(start))
                {
                    if (helper == null)
                        throw new AppException(TextId.WorkerNotConnected);
                    var limit = Stopwatch.StartNew();
                    while (!connection.Wait(100))
                    {
                        if (helper.HasExited || limit.Elapsed.TotalSeconds >= 15)
                            throw new AppException(TextId.WorkerNotConnected);
                    }
                    if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint client) || client != (uint)helper.Id)
                        throw new AppException(TextId.InvalidSession);
                }
                return new FanSession(pipe);
            }
            catch (Win32Exception error)
            {
                pipe.Dispose();
                if (error.NativeErrorCode == 1223)
                    throw new AppException(TextId.UacCanceled, inner: error);
                throw;
            }
            catch
            {
                pipe.Dispose();
                throw;
            }
        }

        internal FanReport Request(FanCommand command, int firstPercent = 0, int secondPercent = 0)
        {
            if (command == FanCommand.SetManual)
                ValidateManualPercent(firstPercent, secondPercent);
            lock (requestLock)
            {
                Task<FanReport> response = Task.Run(() =>
                {
                    byte[] request = { (byte)command, (byte)firstPercent, (byte)secondPercent };
                    pipe.Write(request);
                    pipe.Flush();
                    var reader = new BinaryReader(pipe);
                    return new FanReport {
                        Count = reader.ReadInt32(), First = reader.ReadInt32(), Second = reader.ReadInt32(),
                        FirstPercent = reader.ReadInt32(), SecondPercent = reader.ReadInt32(),
                        Message = new AppMessage((TextId)reader.ReadInt32(), reader.ReadString())
                    };
                });
                if (Task.WhenAny(response, Task.Delay(4500)).GetAwaiter().GetResult() != response)
                {
                    pipe.Dispose();
                    throw new AppException(TextId.DriverTimeout);
                }
                return response.GetAwaiter().GetResult();
            }
        }

        internal static int RunWorker(string token, uint expectedServer)
        {
            // The UI server may identify the worker without impersonating its elevated token.
            using (var pipe = new NamedPipeClientStream(".", PipeName(token), PipeDirection.InOut,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Identification))
            {
                pipe.Connect(8000);
                if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint server) || server != expectedServer)
                    return 1;
                using (var output = new BinaryWriter(pipe))
                {
                    AsusWmiFans driver = null;
                    var report = new FanReport();
                    var clock = Stopwatch.StartNew();
                    var nextSafetyCheck = TimeSpan.Zero;
                    var spinUpDeadline = TimeSpan.Zero;
                    int stoppedSamples = 0;
                    try
                    {
                        try
                        {
                            driver = new AsusWmiFans();
                            ReadRpm(driver, report);
                        }
                        catch (Exception error)
                        {
                            report.Message = AppMessage.FromException(error);
                        }

                        void Watchdog()
                        {
                            if (!report.Manual || clock.Elapsed < nextSafetyCheck)
                                return;

                            nextSafetyCheck = clock.Elapsed.Add(TimeSpan.FromSeconds(2));
                            try
                            {
                                if (!driver.StillManual())
                                {
                                    ClearManual(report);
                                    report.Message = new AppMessage(TextId.ManualEnded);
                                    return;
                                }
                                AppMessage unsafeTemperature = CheckTemperature();
                                if (!unsafeTemperature.IsEmpty)
                                {
                                    Restore(driver, report, unsafeTemperature);
                                    return;
                                }
                                if (clock.Elapsed >= spinUpDeadline)
                                {
                                    ReadRpm(driver, report);
                                    stoppedSamples = report.First == 0 || report.Second == 0 ? stoppedSamples + 1 : 0;
                                    if (stoppedSamples >= 2)
                                        Restore(driver, report, new AppMessage(TextId.FanStoppedAuto));
                                }
                            }
                            catch (Exception error) when (error is IOException || error is Win32Exception)
                            {
                                Trace.WriteLine(error);
                                Restore(driver, report, new AppMessage(TextId.ReadInterruptedAuto));
                            }
                        }

                        while (true)
                        {
                            byte[] request = new byte[3];
                            Task<bool> received = Task.Run(() =>
                                pipe.ReadAtLeast(request, request.Length, throwOnEndOfStream: false) == request.Length);
                            while (!received.Wait(100))
                                Watchdog();
                            if (!received.GetAwaiter().GetResult())
                                return 0;
                            FanCommand command = (FanCommand)request[0];
                            if (command is not (FanCommand.Read or FanCommand.SetManual or FanCommand.Auto))
                                return 1;
                            Watchdog();

                            if (driver != null)
                            {
                                try
                                {
                                    switch (command)
                                    {
                                        case FanCommand.Read:
                                            break;
                                        case FanCommand.Auto:
                                            Restore(driver, report, new AppMessage(TextId.AutomaticEnabled));
                                            break;
                                        case FanCommand.SetManual:
                                            if (!report.Available)
                                                break;
                                            int firstPercent = request[1];
                                            int secondPercent = request[2];
                                            ValidateManualPercent(firstPercent, secondPercent);
                                            AppMessage unsafeTemperature = CheckTemperature();
                                            if (!unsafeTemperature.IsEmpty)
                                            {
                                                Restore(driver, report, unsafeTemperature);
                                                break;
                                            }
                                            driver.SetManualPercent(firstPercent, secondPercent);
                                            if (!report.Manual)
                                            {
                                                spinUpDeadline = clock.Elapsed.Add(TimeSpan.FromSeconds(4));
                                                stoppedSamples = 0;
                                                nextSafetyCheck = clock.Elapsed.Add(TimeSpan.FromSeconds(2));
                                            }
                                            report.FirstPercent = firstPercent;
                                            report.SecondPercent = secondPercent;
                                            report.Message = default;
                                            break;
                                    }
                                    ReadRpm(driver, report);
                                }
                                catch (Exception error)
                                {
                                    Restore(driver, report, AppMessage.FromException(error));
                                    // Refresh RPM on the next poll after an interrupted command or read.
                                    report.First = report.Second = -1;
                                }
                            }
                            output.Write(report.Count);
                            output.Write(report.First);
                            output.Write(report.Second);
                            output.Write(report.FirstPercent);
                            output.Write(report.SecondPercent);
                            output.Write((int)report.Message.Id);
                            output.Write(report.Message.Detail ?? "");
                            output.Flush();
                        }
                    }
                    finally
                    {
                        driver?.Dispose();
                    }
                }
            }
        }

        private static void ReadRpm(AsusWmiFans driver, FanReport report)
        {
            (report.First, report.Second) = driver.ReadSpeeds();
            report.Count = 2;
        }

        internal static void ValidateManualPercent(int left, int right)
        {
            if (left is < MinimumLeftPercent or > MaximumPercent || right is < MinimumRightPercent or > MaximumPercent)
                throw new AppException(TextId.InvalidPercent);
        }

        private static AppMessage CheckTemperature()
        {
            double? temperature = Hardware.ReadWindowsTemperature();
            if (!temperature.HasValue)
                return new AppMessage(TextId.TemperatureMissingAuto);
            if (temperature >= ReturnToAutomaticTemperature)
                return new AppMessage(TextId.TemperatureHighAuto, ReturnToAutomaticTemperature.ToString(CultureInfo.InvariantCulture));
            return default;
        }

        private static void ClearManual(FanReport report)
        {
            report.FirstPercent = report.SecondPercent = -1;
        }

        private static void Restore(AsusWmiFans driver, FanReport report, AppMessage message)
        {
            driver.RestoreAutomatic();
            ClearManual(report);
            report.Message = message;
        }

        public void Dispose()
        {
            pipe.Dispose();
        }
    }
}
