using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows.Interop;
using System.Windows.Threading;
using Windows.Media;
using Windows.Storage.Streams;

namespace Winamplay;

public enum MediaKey { PlayPause, Play, Pause, Stop, Next, Previous }

/// <summary>
/// Global media-key support. Media keys can reach a desktop app in several ways depending on
/// the machine (keyboard driver, vendor hotkey software, other media apps), so several
/// mechanisms are combined and de-duplicated:
///  1. RegisterHotKey for VK_MEDIA_* (works in the background when no other app owns the key).
///  2. A low-level keyboard hook for any key another app already registered.
///  3. Windows SystemMediaTransportControls (SMTC): Windows routes media keys / APPCOMMANDs from
///     vendor software to the active media session, and the volume flyout shows our track.
///  4. WM_APPCOMMAND on our own window (focused window, headset buttons).
/// </summary>
public sealed class MediaKeys : IDisposable
{
    const int WM_HOTKEY = 0x0312;
    const int WM_APPCOMMAND = 0x0319;
    const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
    const int WH_KEYBOARD_LL = 13;

    const uint VK_MEDIA_NEXT_TRACK = 0xB0;
    const uint VK_MEDIA_PREV_TRACK = 0xB1;
    const uint VK_MEDIA_STOP = 0xB2;
    const uint VK_MEDIA_PLAY_PAUSE = 0xB3;
    const uint MOD_NOREPEAT = 0x4000;

    static readonly (int id, uint vk, MediaKey key, string name)[] Keys =
    {
        (0xA001, VK_MEDIA_PLAY_PAUSE, MediaKey.PlayPause, "Play/Pause"),
        (0xA002, VK_MEDIA_STOP, MediaKey.Stop, "Stop"),
        (0xA003, VK_MEDIA_NEXT_TRACK, MediaKey.Next, "Next"),
        (0xA004, VK_MEDIA_PREV_TRACK, MediaKey.Previous, "Previous"),
    };

    readonly HwndSource _source;
    readonly Dispatcher _dispatcher;
    readonly Action<MediaKey> _handler;
    readonly List<int> _registered = new();
    readonly HashSet<uint> _hookedVks = new();
    readonly HashSet<uint> _keysDown = new();
    readonly LowLevelKeyboardProc? _hookProc; // keep a reference so the GC doesn't collect it
    IntPtr _hook;
    SystemMediaTransportControls? _smtc;
    MediaKey _lastKey;
    long _lastKeyTicks;

    /// <summary>Human-readable summary of how media keys are wired up (shown as a tooltip).</summary>
    public string Diagnostics { get; }

    public MediaKeys(IntPtr hwnd, Action<MediaKey> handler)
    {
        _handler = handler;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _source = HwndSource.FromHwnd(hwnd);
        _source.AddHook(WndProc);

        var info = new List<string>();

        // 1. Global hotkeys. WINAMPLAY_NO_HOTKEYS=1 skips them (for testing the other paths).
        bool skipHotkeys = Environment.GetEnvironmentVariable("WINAMPLAY_NO_HOTKEYS") == "1";
        var claimed = new List<string>();
        foreach (var (id, vk, _, name) in Keys)
        {
            if (!skipHotkeys && RegisterHotKey(hwnd, id, MOD_NOREPEAT, vk)) _registered.Add(id);
            else { _hookedVks.Add(vk); claimed.Add(name); }
        }
        info.Add(claimed.Count == 0 ? "Hotkeys: all registered" : $"Hotkeys owned by another app: {string.Join(", ", claimed)}");

        // 2. Low-level hook for keys we couldn't register (skipped entirely if all registered).
        if (_hookedVks.Count > 0 && Environment.GetEnvironmentVariable("WINAMPLAY_NO_HOOK") != "1")
        {
            _hookProc = HookCallback;
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _hookProc, GetModuleHandle(null), 0);
            info.Add(_hook != IntPtr.Zero ? "Keyboard hook: active for those keys" : $"Keyboard hook failed ({Marshal.GetLastWin32Error()})");
        }

        // 3. Windows media session.
        try
        {
            _smtc = SystemMediaTransportControlsInterop.GetForWindow(hwnd);
            _smtc.IsEnabled = true;
            _smtc.IsPlayEnabled = true;
            _smtc.IsPauseEnabled = true;
            _smtc.IsStopEnabled = true;
            _smtc.IsNextEnabled = true;
            _smtc.IsPreviousEnabled = true;
            _smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
            _smtc.ButtonPressed += Smtc_ButtonPressed;
            info.Add("Windows media session: active");
        }
        catch (Exception ex)
        {
            _smtc = null;
            info.Add($"Windows media session unavailable: {ex.Message}");
        }

        Diagnostics = string.Join("\n", info);
    }

    // ---------------- dispatch (de-duplicated) ----------------

    void Raise(MediaKey key)
    {
        // The same physical press can arrive through more than one path; collapse those.
        long now = Stopwatch.GetTimestamp();
        if (key == _lastKey && Stopwatch.GetElapsedTime(_lastKeyTicks, now) < TimeSpan.FromMilliseconds(250)) return;
        _lastKey = key;
        _lastKeyTicks = now;
        _handler(key);
    }

    void RaiseAsync(MediaKey key) => _dispatcher.BeginInvoke(() => Raise(key));

    // ---------------- window messages ----------------

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            foreach (var k in Keys)
            {
                if (k.id == id) { Raise(k.key); handled = true; break; }
            }
        }
        else if (msg == WM_APPCOMMAND)
        {
            int cmd = (int)((lParam.ToInt64() >> 16) & 0x0FFF);
            MediaKey? key = cmd switch
            {
                14 => MediaKey.PlayPause,  // APPCOMMAND_MEDIA_PLAY_PAUSE
                46 => MediaKey.Play,       // APPCOMMAND_MEDIA_PLAY
                47 => MediaKey.Pause,      // APPCOMMAND_MEDIA_PAUSE
                13 => MediaKey.Stop,       // APPCOMMAND_MEDIA_STOP
                11 => MediaKey.Next,       // APPCOMMAND_MEDIA_NEXTTRACK
                12 => MediaKey.Previous,   // APPCOMMAND_MEDIA_PREVIOUSTRACK
                _ => null,
            };
            if (key is { } k)
            {
                Raise(k);
                handled = true;
                return new IntPtr(1);
            }
        }
        return IntPtr.Zero;
    }

    // ---------------- low-level keyboard hook ----------------

    IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            uint vk = (uint)Marshal.ReadInt32(lParam); // KBDLLHOOKSTRUCT.vkCode
            if (_hookedVks.Contains(vk))
            {
                int msg = wParam.ToInt32();
                if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                {
                    if (_keysDown.Add(vk)) // ignore auto-repeat
                    {
                        foreach (var k in Keys)
                            if (k.vk == vk) { RaiseAsync(k.key); break; } // keep the hook fast
                    }
                }
                else if (msg == WM_KEYUP || msg == WM_SYSKEYUP)
                {
                    _keysDown.Remove(vk);
                }
                return new IntPtr(1); // swallow: Winamplay handles this key
            }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    // ---------------- Windows media session ----------------

    void Smtc_ButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        MediaKey? key = args.Button switch
        {
            SystemMediaTransportControlsButton.Play => MediaKey.Play,
            SystemMediaTransportControlsButton.Pause => MediaKey.Pause,
            SystemMediaTransportControlsButton.Stop => MediaKey.Stop,
            SystemMediaTransportControlsButton.Next => MediaKey.Next,
            SystemMediaTransportControlsButton.Previous => MediaKey.Previous,
            _ => null,
        };
        if (key is { } k) RaiseAsync(k); // arrives on a background thread
    }

    public void UpdateState(bool playing, bool paused, bool hasTrack)
    {
        if (_smtc == null) return;
        try
        {
            _smtc.PlaybackStatus = !hasTrack ? MediaPlaybackStatus.Closed
                : paused ? MediaPlaybackStatus.Paused
                : playing ? MediaPlaybackStatus.Playing
                : MediaPlaybackStatus.Stopped;
        }
        catch { }
    }

    public async void UpdateTrack(string title, string? artist, string? album, byte[]? art)
    {
        if (_smtc == null) return;
        try
        {
            var du = _smtc.DisplayUpdater;
            du.ClearAll();
            du.Type = MediaPlaybackType.Music;
            du.MusicProperties.Title = title;
            du.MusicProperties.Artist = artist ?? "";
            du.MusicProperties.AlbumTitle = album ?? "";
            if (art is { Length: > 0 })
            {
                var stream = new InMemoryRandomAccessStream();
                await stream.WriteAsync(art.AsBuffer());
                stream.Seek(0);
                du.Thumbnail = RandomAccessStreamReference.CreateFromStream(stream);
            }
            du.Update();
        }
        catch { }
    }

    public void ClearTrack()
    {
        if (_smtc == null) return;
        try
        {
            _smtc.DisplayUpdater.ClearAll();
            _smtc.DisplayUpdater.Update();
            _smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
        }
        catch { }
    }

    public void Dispose()
    {
        foreach (var id in _registered) UnregisterHotKey(_source.Handle, id);
        _registered.Clear();
        if (_hook != IntPtr.Zero) { UnhookWindowsHookEx(_hook); _hook = IntPtr.Zero; }
        if (_smtc != null)
        {
            _smtc.ButtonPressed -= Smtc_ButtonPressed;
            try { _smtc.PlaybackStatus = MediaPlaybackStatus.Closed; _smtc.IsEnabled = false; } catch { }
            _smtc = null;
        }
        _source.RemoveHook(WndProc);
    }

    // ---------------- Win32 ----------------

    delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandle(string? lpModuleName);
}
