// Diagnostic-only window. It uses the candidate's Avalonia assemblies without
// loading the application, its styles, or the shared backdrop component.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Themes.Fluent;

internal static class BackdropReference
{
    [STAThread]
    public static int Main(string[] args) =>
        AppBuilder.Configure<ReferenceApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
}

internal sealed class ReferenceApp : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        var desktop = (IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;
        var mode = desktop.Args![0];
        var reportPath = desktop.Args[1];
        var acrylic = mode.StartsWith("avalonia-", StringComparison.Ordinal);
        var window = new Window
        {
            Title = "Backdrop reference: " + mode,
            Width = 640,
            Height = 420,
            Position = new PixelPoint(80, 80),
            Background = Brushes.Transparent,
            TransparencyBackgroundFallback = Brushes.Magenta,
            TransparencyLevelHint = acrylic
                ? new[] { WindowTransparencyLevel.AcrylicBlur }
                : new[] { WindowTransparencyLevel.Transparent },
            Content = new Border
            {
                Background = Brushes.DimGray,
                Width = 260,
                Height = 36,
                Child = new TextBlock
                {
                    Text = mode,
                    Foreground = Brushes.White,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                }
            }
        };
        window.Opened += (_, _) =>
        {
            var handle = window.TryGetPlatformHandle()!.Handle;
            int? extendResult = null;
            int? setResult = null;
            if (OperatingSystem.IsWindows())
            {
                if (mode is "avalonia-full-frame" or "system-acrylic")
                {
                    var margins = new NativeBackdrop.Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                    extendResult = NativeBackdrop.DwmExtendFrameIntoClientArea(handle, ref margins);
                }
                if (mode is "avalonia-after-open" or "avalonia-full-frame")
                {
                    var enabled = 1;
                    setResult = NativeBackdrop.DwmSetWindowAttribute(handle, 17, ref enabled, sizeof(int));
                }
                if (mode == "system-acrylic")
                {
                    var transientWindow = 3;
                    setResult = NativeBackdrop.DwmSetWindowAttribute(handle, 38, ref transientWindow, sizeof(int));
                }
            }
            object adapters;
            try { adapters = OperatingSystem.IsWindows() ? NativeBackdrop.ReadAdapters() : Array.Empty<object>(); }
            catch (Exception error) { adapters = new { error = error.Message }; }
            File.WriteAllText(reportPath, JsonSerializer.Serialize(new
            {
                mode,
                actualTransparency = window.ActualTransparencyLevel.ToString(),
                windowHandle = handle.ToInt64(),
                extendFrameResult = extendResult,
                setBackdropResult = setResult,
                adapters
            }, new JsonSerializerOptions { WriteIndented = true }));
            if (desktop.Args.Length > 2 && desktop.Args[2] == "--close-after-report")
                Avalonia.Threading.Dispatcher.UIThread.Post(window.Close);
        };
        desktop.MainWindow = window;
        base.OnFrameworkInitializationCompleted();
    }
}

internal static class NativeBackdrop
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Margins { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")]
    internal static extern int DwmExtendFrameIntoClientArea(IntPtr window, ref Margins margins);

    [DllImport("dwmapi.dll")]
    internal static extern int DwmSetWindowAttribute(IntPtr window, uint attribute, ref int value, int size);

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid iid, out IntPtr factory);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumAdapters1(IntPtr factory, uint index, out IntPtr adapter);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDesc1(IntPtr adapter, out AdapterDescription description);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AdapterDescription
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubsystemId, Revision;
        public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    internal static object[] ReadAdapters()
    {
        var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        Marshal.ThrowExceptionForHR(CreateDXGIFactory1(ref iid, out var factory));
        var adapters = new List<object>();
        try
        {
            var enumerate = Marshal.GetDelegateForFunctionPointer<EnumAdapters1>(
                Marshal.ReadIntPtr(Marshal.ReadIntPtr(factory), 12 * IntPtr.Size));
            for (uint index = 0; ; index++)
            {
                var result = enumerate(factory, index, out var adapter);
                if (result == unchecked((int)0x887A0002)) break; // DXGI_ERROR_NOT_FOUND
                Marshal.ThrowExceptionForHR(result);
                try
                {
                    var describe = Marshal.GetDelegateForFunctionPointer<GetDesc1>(
                        Marshal.ReadIntPtr(Marshal.ReadIntPtr(adapter), 10 * IntPtr.Size));
                    Marshal.ThrowExceptionForHR(describe(adapter, out var description));
                    adapters.Add(new
                    {
                        name = description.Description,
                        flags = description.Flags,
                        software = (description.Flags & 2) != 0,
                        vendorId = description.VendorId,
                        deviceId = description.DeviceId,
                        dedicatedVideoBytes = description.DedicatedVideoMemory.ToUInt64()
                    });
                }
                finally { Marshal.Release(adapter); }
            }
        }
        finally { Marshal.Release(factory); }
        return adapters.ToArray();
    }
}
