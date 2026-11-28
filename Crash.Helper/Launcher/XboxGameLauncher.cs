using System;
using System.Runtime.InteropServices;

namespace Crash.Helper.Launcher
{
    internal static class XboxGameLauncher
    {
        // Windows resolves this package registration to the current installation directory.
        private const string AppUserModelId = "38985CA0.CBTPCMS_5bkah9njm3e9g!CrashBandicootNSaneTrilogy";
        private const uint LocalServer = 4;
        private const uint ApartmentThreaded = 2;
        private const int ApartmentAlreadyInitialized = unchecked((int)0x80010106);

        internal static void Launch(string arguments)
        {
            int initialization = CoInitializeEx(IntPtr.Zero, ApartmentThreaded);
            if (initialization != ApartmentAlreadyInitialized) Marshal.ThrowExceptionForHR(initialization);
            try
            {
                var classId = new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C");
                var interfaceId = typeof(IApplicationActivationManager).GUID;
                Marshal.ThrowExceptionForHR(CoCreateInstance(ref classId, IntPtr.Zero, LocalServer, ref interfaceId, out var manager));
                try { Marshal.ThrowExceptionForHR(manager.ActivateApplication(AppUserModelId, arguments, 0, out _)); }
                finally { Marshal.ReleaseComObject(manager); }
            }
            finally
            {
                if (initialization >= 0) CoUninitialize();
            }
        }

        [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IApplicationActivationManager
        {
            [PreserveSig]
            int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
                [MarshalAs(UnmanagedType.LPWStr)] string arguments, uint options, out uint processId);
        }

        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern int CoInitializeEx(IntPtr reserved, uint mode);

        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern void CoUninitialize();

        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern int CoCreateInstance(ref Guid classId, IntPtr outer, uint context, ref Guid interfaceId,
            [MarshalAs(UnmanagedType.Interface)] out IApplicationActivationManager manager);
    }
}
