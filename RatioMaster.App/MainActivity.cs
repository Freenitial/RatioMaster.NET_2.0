// Android entry point, compiled only for the Android target.
#if ANDROID
using System.Runtime.Versioning;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Runtime;
using Android.Window;
using AndroidX.Core.View;
using Avalonia;
using Avalonia.Android;
using RatioMaster.Services;

namespace RatioMaster;

/// <summary>
/// Initializes Avalonia's Android application and shared single-view lifetime.
/// </summary>
[Application]
public class MainApplication : AvaloniaAndroidApplication<App>
{
    // Android instantiates the Application via this (handle, ownership) ctor through JNI.
    public MainApplication(IntPtr javaReference, JniHandleOwnership transfer)
        : base(javaReference, transfer)
    {
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
        => base.CustomizeAppBuilder(builder).WithInterFont();
}

/// <summary>
/// Hosts the shared view and handles configuration changes without recreating it.
/// The AndroidX insets listener forwards safe-area changes to <see cref="MobileInsets"/>.
/// </summary>
[Activity(
    Label = "RatioMaster.NET",
    Theme = "@style/MyTheme.NoActionBar",
    Icon = "@mipmap/icon",
    MainLauncher = true,
    EnableOnBackInvokedCallback = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode
        | ConfigChanges.Locale | ConfigChanges.LayoutDirection)]
public class MainActivity : AvaloniaMainActivity, ILocalNetworkPermission
{
    private const int NotificationPermissionRequestCode = 1;
    private const string PermissionPreferences = "ratiomaster.permissions";
    private const string NotificationPermissionAsked = "post_notifications_asked";
    private const int LocalNetworkPermissionRequestCode = 2;
    private const string LocalNetworkPermission = "android.permission.ACCESS_LOCAL_NETWORK";
    private const string LocalNetworkPermissionAsked = "local_network_asked";
    private BackInvokedCallback? backCallback;
    private TaskCompletionSource<LocalNetworkPermissionResult>? localNetworkRequest;
    private bool resumed;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        // Forward inset changes, including rotation, without consuming the system's insets.
        if (Window?.DecorView is { } decor)
        {
            ViewCompat.SetOnApplyWindowInsetsListener(decor, new SafeAreaInsetsListener());
        }

        ForegroundSessionBridge.Attach(this);
        SessionNetworkAccess.Provider = this;
        RequestNotificationPermissionOnce();
    }

    protected override void OnResume()
    {
        base.OnResume();
        resumed = true;

        if (OperatingSystem.IsAndroidVersionAtLeast(33) && backCallback is null)
        {
            // Avalonia registers its callback in OnStart; register afterwards at the same priority.
            backCallback = new BackInvokedCallback(this);
            OnBackInvokedDispatcher.RegisterOnBackInvokedCallback(
                IOnBackInvokedDispatcher.PriorityDefault, backCallback);
        }
    }

    /// <summary>
    /// A language chosen in the system settings (device language, or the per-app language of Android 13+)
    /// applies at once, without recreating the view.
    /// </summary>
    public override void OnConfigurationChanged(Android.Content.Res.Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        string? applicationTag = null;
        if (OperatingSystem.IsAndroidVersionAtLeast(33) && GetSystemService(LocaleService) is LocaleManager manager)
            applicationTag = manager.ApplicationLocales.IsEmpty ? string.Empty : manager.ApplicationLocales.Get(0)?.ToLanguageTag();
        RatioMaster.Localization.Language.FollowSystem(applicationTag);
    }

    [ObsoletedOSPlatform("android33.0")]
    public override void OnBackPressed() => HandleBack();

    private void HandleBack()
    {
        if (RatioMaster.App.TryDismissDialog?.Invoke() == true)
        {
            return;
        }

        if (SessionActivity.IsActive)
        {
            MoveTaskToBack(true);
        }
        else
        {
            Finish();
        }
    }

    private void UnregisterBackCallback()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(33) && backCallback is { } callback)
        {
            OnBackInvokedDispatcher.UnregisterOnBackInvokedCallback(callback);
            backCallback = null;
            callback.Dispose();
        }
    }

    private void RequestNotificationPermissionOnce()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            return;
        }

        using ISharedPreferences preferences = GetSharedPreferences(PermissionPreferences, FileCreationMode.Private)!;
        if (preferences.GetBoolean(NotificationPermissionAsked, false))
        {
            return;
        }

        // Apply updates memory immediately and schedules persistence before the activity is stopped.
        // Record the attempt before opening the system dialog, including cancellation or recreation.
        MarkNotificationPermissionAsked();

        // Notification permission does not gate starting a foreground service.
        if (CheckSelfPermission(Android.Manifest.Permission.PostNotifications) != Permission.Granted)
        {
            RequestPermissions([Android.Manifest.Permission.PostNotifications], NotificationPermissionRequestCode);
        }
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);

        if (requestCode == NotificationPermissionRequestCode)
        {
            // A denial or an empty cancellation result must not trigger another automatic request.
            MarkNotificationPermissionAsked();
        }
        if (requestCode == LocalNetworkPermissionRequestCode && localNetworkRequest is { } request)
        {
            localNetworkRequest = null;
            request.TrySetResult(grantResults.Length == 0 ? LocalNetworkPermissionResult.Cancelled
                : CheckSelfPermission(LocalNetworkPermission) == Permission.Granted
                    ? LocalNetworkPermissionResult.Granted : LocalNetworkPermissionResult.Denied);
        }
    }

    bool ILocalNetworkPermission.IsGranted => !OperatingSystem.IsAndroidVersionAtLeast(37)
        || CheckSelfPermission(LocalNetworkPermission) == Permission.Granted;

    Task<LocalNetworkPermissionResult> ILocalNetworkPermission.RequestAsync()
    {
        if (((ILocalNetworkPermission)this).IsGranted) return Task.FromResult(LocalNetworkPermissionResult.Granted);
        if (localNetworkRequest is { } pending) return pending.Task;
        if (!resumed || IsFinishing || IsDestroyed) return Task.FromResult(LocalNetworkPermissionResult.Cancelled);
        using ISharedPreferences preferences = GetSharedPreferences(PermissionPreferences, FileCreationMode.Private)!;
        if (preferences.GetBoolean(LocalNetworkPermissionAsked, false)) return Task.FromResult(LocalNetworkPermissionResult.Denied);
        using ISharedPreferencesEditor editor = preferences.Edit()!;
        editor.PutBoolean(LocalNetworkPermissionAsked, true);
        editor.Apply();
        TaskCompletionSource<LocalNetworkPermissionResult> request = new(TaskCreationOptions.RunContinuationsAsynchronously);
        localNetworkRequest = request;
        try { RequestPermissions([LocalNetworkPermission], LocalNetworkPermissionRequestCode); }
        catch (Exception exception)
        {
            localNetworkRequest = null;
            Android.Util.Log.Warn("RatioMaster", "Unable to request local network permission: " + exception.Message);
            request.TrySetResult(LocalNetworkPermissionResult.Cancelled);
        }
        return request.Task;
    }

    private void MarkNotificationPermissionAsked()
    {
        using ISharedPreferences preferences = GetSharedPreferences(PermissionPreferences, FileCreationMode.Private)!;
        using ISharedPreferencesEditor editor = preferences.Edit()!;
        editor.PutBoolean(NotificationPermissionAsked, true);
        editor.Apply();
    }

    // Single-view hosts have no closing event; persist when the activity loses the foreground.
    protected override void OnPause()
    {
        resumed = false;
        UnregisterBackCallback();
        base.OnPause();
        try
        {
            RatioMaster.App.PersistSession?.Invoke();
        }
        catch
        {
            // best-effort persistence
        }
    }

    protected override void OnDestroy()
    {
        if (ReferenceEquals(SessionNetworkAccess.Provider, this)) SessionNetworkAccess.Provider = null;
        localNetworkRequest?.TrySetResult(LocalNetworkPermissionResult.Cancelled);
        localNetworkRequest = null;
        UnregisterBackCallback();
        base.OnDestroy();
    }

    [SupportedOSPlatform("android33.0")]
    private sealed class BackInvokedCallback(MainActivity activity) : Java.Lang.Object, IOnBackInvokedCallback
    {
        public void OnBackInvoked() => activity.HandleBack();
    }
}

/// <summary>Passes the insets of the system to <see cref="MobileInsets"/> without consuming them: Android still uses them itself.</summary>
internal sealed class SafeAreaInsetsListener : Java.Lang.Object, IOnApplyWindowInsetsListener
{
    public WindowInsetsCompat? OnApplyWindowInsets(Android.Views.View? view, WindowInsetsCompat? insets)
    {
        if (insets is null) return insets;
        Avalonia.Thickness Read(int types) => insets.GetInsets(types) is { } area ? new(area.Left, area.Top, area.Right, area.Bottom) : default;
        MobileInsets.Update(
            bars: Read(WindowInsetsCompat.Type.SystemBars() | WindowInsetsCompat.Type.DisplayCutout()),
            gestures: Read(WindowInsetsCompat.Type.SystemGestures()),
            mandatoryGestures: Read(WindowInsetsCompat.Type.MandatorySystemGestures()));
        return insets;
    }
}
#endif
