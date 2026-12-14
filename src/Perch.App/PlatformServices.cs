using Perch.Platform;
#if WINDOWS
using Impl = Perch.Platform.Windows;
#else
using Impl = Perch.Platform.Mac;
#endif

namespace Perch.Avalonia;

/// <summary>
/// The app's composition root for platform services: constructs the per-OS implementations of
/// Perch.Core's platform interfaces so no UI code references a concrete Win32/AppKit type directly. The
/// implementation set is chosen at compile time by the target framework — the <c>net10.0-windows</c> head
/// binds <see cref="Perch.Platform.Windows"/>, the cross-platform <c>net10.0</c> head binds
/// <see cref="Perch.Platform.Mac"/> — so a Windows-only dependency never even compiles into the mac head.
/// </summary>
internal static class PlatformServices
{
    public static IWindowActivator WindowActivator { get; } = new Impl.WindowActivator();
    public static ISessionLauncher SessionLauncher { get; } = new Impl.SessionLauncher();
    public static IPathInstaller PathInstaller { get; } = new Impl.PathInstaller();
    public static ILoginItem LoginItem { get; } = new Impl.LoginItem();
    public static IAudioCue AudioCue { get; } = new Impl.AudioCue();
    public static IWindowChrome WindowChrome { get; } = new Impl.WindowChrome();
    // Reserves a screen edge (Windows AppBar) so Docked mode's column isn't covered by maximized windows.
    public static IEdgeReservation EdgeReservation { get; } = new Impl.EdgeReservation();
    public static IVirtualDesktopManager VirtualDesktops { get; } = new Impl.VirtualDesktopManager();
    public static IImageClipboard ImageClipboard { get; } = new Impl.ImageClipboard();
    public static IUrlOpener UrlOpener { get; } = new Impl.UrlOpener();
    // Reveal a file in the OS file manager / open it in VS Code (the session UI's file-reference actions).
    public static IFileRevealer FileRevealer { get; } = new Impl.FileRevealer();
    // Resolves a session's host editor/IDE from its process ancestry (drives the overlay's IDE glyph).
    public static IIdeHostDetector IdeHostDetector { get; } = new Impl.IdeHostDetector();
    // The OS "reduce motion" preference: pulsing attention cues fall back to a steady ring (see Rendering/Pulse).
    public static IMotionPreference MotionPreference { get; } = new Impl.MotionPreference();
    // When the device last shut down, for a shutdown Perch didn't stamp itself (session recovery's ShutdownClock).
    public static IPowerHistory PowerHistory { get; } = new Impl.PowerHistory();
#if WINDOWS
    public static IAppIconProvider AppIconProvider { get; } = new Impl.WindowsAppIconProvider();
    public static ISystemMetrics SystemMetrics { get; } = new Impl.WindowsSystemMetrics();
    // Whole-machine process sampling for the resource monitor (docs/resource-diagnostics-plan.md).
    public static IProcessTable ProcessTable { get; } = new Impl.WindowsProcessTable();
    // Temperatures (thermal zones, NVIDIA GPUs, disks) for the overlay chip and the monitor (docs/system-monitor-plan.md).
    public static ISensorReader SensorReader { get; } = new Impl.WindowsSensorReader();
    // One picked process's threads, memory map and modules (system-monitor-plan SM5).
    public static IProcessInspector ProcessInspector { get; } = new Impl.WindowsProcessInspector();
    // The WSL VM and Docker's containers behind vmmemWSL, never starting either (system-monitor-plan SM6).
    public static ILinuxVmReader LinuxVmReader { get; } = new Impl.WindowsLinuxVmReader();
    // Windows/Linux store the OAuth blob in ~/.claude/.credentials.json — the portable file reader.
    public static IClaudeCredentials ClaudeCredentials { get; } = new FileClaudeCredentials();
    // The Social feature's OAuth refresh token, protected at rest by DPAPI (current user).
    public static ISecretStore SecretStore { get; } = new Impl.WindowsSecretStore();
    // Windows Do Not Disturb / Focus Assist quiet hours (SHQueryUserNotificationState).
    public static IDoNotDisturb DoNotDisturb { get; } = new Impl.WindowsDoNotDisturb();
#else
    public static IAppIconProvider AppIconProvider { get; } = new Impl.AppIconProvider();
    public static ISystemMetrics SystemMetrics { get; } = new Impl.SystemMetrics();
    // The portable fallback until the mac head has a libproc table (resource-diagnostics-plan R5).
    public static IProcessTable ProcessTable { get; } = new ManagedProcessTable(SystemMetrics);
    // No sensors on this head yet (system-monitor-plan: macOS is a later phase).
    public static ISensorReader SensorReader { get; } = new NullSensorReader();
    public static IProcessInspector ProcessInspector { get; } = new NullProcessInspector();
    public static ILinuxVmReader LinuxVmReader { get; } = new NullLinuxVmReader();
    // macOS keeps the OAuth blob in the login Keychain (with a file fallback for a Linux head).
    public static IClaudeCredentials ClaudeCredentials { get; } = new Impl.KeychainClaudeCredentials();
    // The Social feature's OAuth refresh token, kept in the login Keychain.
    public static ISecretStore SecretStore { get; } = new Impl.KeychainSecretStore();
    // macOS Focus / Do Not Disturb (stub for now — reports not-active).
    public static IDoNotDisturb DoNotDisturb { get; } = new Impl.MacDoNotDisturb();
#endif

    /// <summary>Whether the OS capability a <see cref="Perch.Data.SettingDescriptor"/> depends on exists on
    /// this platform. Settings that fail this are hidden from the catalogue and search — the composition root
    /// is the right place for the mapping, since it's what resolved the seam in the first place.</summary>
    public static bool Supports(Perch.Data.PlatformFeature feature) => feature switch
    {
        Perch.Data.PlatformFeature.EdgeReservation => EdgeReservation.IsSupported,
        Perch.Data.PlatformFeature.DoNotDisturbToggle => DoNotDisturb.CanToggle,
        _ => true,
    };

    public static ISessionLock CreateSessionLock() => new Impl.SessionLock();
    public static IGlobalHotkey CreateGlobalHotkey() => new Impl.GlobalHotkey();

    // "Who has the microphone" is entirely OS-specific (on Windows: the CapabilityAccessManager consent
    // ledger joined with WASAPI capture sessions), so it resolves like any other platform seam. The mac
    // implementation is still a stub, which the contract expresses as "can't report" rather than "idle".
    public static IMicrophoneMonitor CreateMicrophoneMonitor() => new Impl.MicrophoneMonitor();

    // The now-playing controller lives in the app head (not a platform project) because it needs the
    // Windows-10 WinRT projection the head already targets — same arrangement as the Action-Center toast
    // notifier. Dual-guarded like the notifier: compiled only on the Windows head, and gated at runtime so
    // a Windows binary running elsewhere falls back to the no-op.
    public static IMediaController CreateMediaController() =>
#if WINDOWS
        OperatingSystem.IsWindows() ? new Media.WindowsMediaController() : new Media.NullMediaController();
#else
        new Media.NullMediaController();
#endif
}
