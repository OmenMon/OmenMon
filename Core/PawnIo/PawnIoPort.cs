  //\\   OmenMon: Hardware Monitoring & Control Utility
 //  \\  Copyright © 2023 Piotr Szczepański * License: GPL3
     //  https://omenmon.github.io/

using System;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace OmenMon.PawnIo {

    // Embedded Controller port access through the PawnIO driver
    // (https://pawnio.eu/), replacing the vulnerable WinRing0 driver.
    //
    // The signed LpcACPIEC module (LGPL-2.1, from namazso/PawnIO.Modules)
    // only exposes byte reads and writes on ports 0x62 and 0x66;
    // the 0x80/0x81 handshake and the Global\Access_EC lock stay in
    // OmenMon's own Embedded Controller implementation, as before.
    //
    // Same static surface as OmenMon.Driver.Ring0, so that Hardware\Ec.cs
    // only needs a using alias to switch drivers.
    public static class PawnIoPort {

        private const string DevicePath = @"\\?\GLOBALROOT\Device\PawnIO";
        private const string ModuleResource = "OmenMon.PawnIo.LpcACPIEC.bin";
        private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO";

        private const uint DeviceType = 41394u << 16;
        private const uint IoctlLoadBinary = DeviceType | (0x821 << 2);
        private const uint IoctlExecute = DeviceType | (0x841 << 2);
        private const int FunctionNameLength = 32;

        private static SafeFileHandle handle;
        private static string status = "";
        private static readonly object sync = new object();

        public static bool IsOpen { get; private set; }

        // Version of the installed PawnIO driver package, or null
        public static string InstalledVersion {
            get {
                try {
                    using RegistryKey key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                        .OpenSubKey(UninstallKey);
                    return key?.GetValue("DisplayVersion") as string;
                } catch {
                    return null;
                }
            }
        }

        public static bool IsInstalled => InstalledVersion != null;

        // Opens the driver and loads the EC port module
        public static void Open() {
            lock(sync) {
                if(IsOpen)
                    return;

                if(!IsInstalled) {
                    status = "ErrPawnIoMissing";
                    return;
                }

                handle = CreateFileW(DevicePath, 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
                if(handle.IsInvalid) {
                    status = "ErrPawnIoOpen|" + new Win32Exception(Marshal.GetLastWin32Error()).Message;
                    handle.Dispose();
                    handle = null;
                    return;
                }

                byte[] module = LoadModule();
                if(module == null
                    || !DeviceIoControl(handle, IoctlLoadBinary, module, module.Length, null, 0, out _, IntPtr.Zero)) {
                    status = "ErrPawnIoLoad|" + new Win32Exception(Marshal.GetLastWin32Error()).Message;
                    handle.Dispose();
                    handle = null;
                    return;
                }

                status = "";
                IsOpen = true;
            }
        }

        // Closing the handle also unloads the module
        public static void Close() {
            lock(sync) {
                IsOpen = false;
                handle?.Dispose();
                handle = null;
            }
        }

        // Last error, as a message identifier understood by Config.GetError(),
        // optionally followed by a pipe and extra details
        public static string GetStatus() {
            return status;
        }

        public static byte ReadIoPort(uint port) {
            return (byte) Execute("ioctl_pio_read", new long[] { port }, 1)[0];
        }

        public static void WriteIoPort(uint port, byte value) {
            Execute("ioctl_pio_write", new long[] { port, value }, 0);
        }

        // Runs a module function: 32-byte zero-padded name, then 64-bit cells
        private static long[] Execute(string name, long[] input, int outputCells) {
            long[] result = new long[Math.Max(outputCells, 1)];
            SafeFileHandle h = handle;
            if(h == null || h.IsInvalid)
                return result;

            byte[] inBuffer = new byte[FunctionNameLength + input.Length * 8];
            Encoding.ASCII.GetBytes(name, 0, Math.Min(name.Length, FunctionNameLength - 1), inBuffer, 0);
            Buffer.BlockCopy(input, 0, inBuffer, FunctionNameLength, input.Length * 8);
            byte[] outBuffer = new byte[outputCells * 8];

            if(DeviceIoControl(h, IoctlExecute, inBuffer, inBuffer.Length,
                outputCells > 0 ? outBuffer : null, outBuffer.Length, out int returned, IntPtr.Zero))
                Buffer.BlockCopy(outBuffer, 0, result, 0, Math.Min(returned, outBuffer.Length));

            return result;
        }

        private static byte[] LoadModule() {
            using Stream stream = typeof(PawnIoPort).Assembly.GetManifestResourceStream(ModuleResource);
            if(stream == null)
                return null;
            using MemoryStream memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFileW(
            string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(
            SafeFileHandle device, uint code, byte[] inBuffer, int inSize,
            byte[] outBuffer, int outSize, out int returned, IntPtr overlapped);

    }

}
