using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using Borderus.Models;
using Borderus.Native;

namespace Borderus.Services;

internal sealed class KeyboardService : IDisposable
{
    private readonly NativeMethods.LowLevelKeyboardProc _keyboardCallback;
    private readonly Dictionary<KeySound, SoundPlayer> _players = new();
    private readonly Dictionary<string, SoundPlayer> _filePlayers = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<int> _pressedKeys = new();
    private readonly object _soundLock = new();
    private KeyboardSettings _settings;
    private BorderSettings? _owner;
    private HashSet<string> _excluded = new(StringComparer.OrdinalIgnoreCase);
    private nint _hook;
    private int _soundQueued;
    private int _systemSpeed;
    private int _systemDelayLevel;
    private int _appliedSpeed = -1;
    private int _appliedDelayLevel = -1;
    private bool _systemRepeatApplied;
    private volatile bool _enabled;
    private volatile bool _disposed;

    public KeyboardService(BorderSettings settings)
    {
        _owner = settings;
        _settings = settings.Keyboard.Copy();
        _enabled = settings.Enabled;
        _excluded = ProcessExclusions.Build(settings.ExcludedProcesses, settings.ExceptionsEnabled);
        if (settings.Keyboard.SystemRepeatDirty)
        {
            _systemDelayLevel = Math.Clamp(settings.Keyboard.OriginalKeyboardDelay, 0, 3);
            _systemSpeed = Math.Clamp(settings.Keyboard.OriginalKeyboardSpeed, 0, 31);
            // A previous run may have exited before putting the user's own values back.
            NativeMethods.SetKeyboardDelayLevel(_systemDelayLevel);
            NativeMethods.SetKeyboardSpeed(_systemSpeed);
        }
        else
        {
            _systemDelayLevel = NativeMethods.GetKeyboardDelayLevel();
            _systemSpeed = NativeMethods.GetKeyboardSpeed();
        }
        settings.Keyboard.OriginalKeyboardDelay = _systemDelayLevel;
        settings.Keyboard.OriginalKeyboardSpeed = _systemSpeed;
        settings.Keyboard.SystemRepeatDirty = false;
        _keyboardCallback = OnKeyboardEvent;
        _hook = NativeMethods.SetWindowsHookEx(NativeMethods.WhKeyboardLl, _keyboardCallback, 0, 0);
        ApplySystemRepeat(settings, _settings, _enabled && _settings.RepeatEnabled);
    }

    public void Apply(BorderSettings settings)
    {
        _owner = settings;
        _excluded = ProcessExclusions.Build(settings.ExcludedProcesses, settings.ExceptionsEnabled);
        KeyboardSettings keyboard = settings.Keyboard.Copy();
        Volatile.Write(ref _settings, keyboard);
        _enabled = settings.Enabled;
        if (!_enabled) lock (_pressedKeys) _pressedKeys.Clear();
        ApplySystemRepeat(settings, keyboard, _enabled && keyboard.RepeatEnabled);
    }

    private void ApplySystemRepeat(BorderSettings owner, KeyboardSettings keyboard, bool repeatEnabled)
    {
        if (repeatEnabled)
        {
            int delayLevel = MapDelayLevel(keyboard.RepeatDelayMs);
            int speed = MapSpeedLevel(keyboard.RepeatIntervalMs);
            if (delayLevel != _appliedDelayLevel)
            {
                NativeMethods.SetKeyboardDelayLevel(delayLevel);
                _appliedDelayLevel = delayLevel;
            }
            if (speed != _appliedSpeed)
            {
                NativeMethods.SetKeyboardSpeed(speed);
                _appliedSpeed = speed;
            }
            _systemRepeatApplied = true;
            owner.Keyboard.SystemRepeatDirty = true;
        }
        else if (_systemRepeatApplied || owner.Keyboard.SystemRepeatDirty)
        {
            NativeMethods.SetKeyboardDelayLevel(_systemDelayLevel);
            NativeMethods.SetKeyboardSpeed(_systemSpeed);
            _appliedDelayLevel = -1;
            _appliedSpeed = -1;
            _systemRepeatApplied = false;
            owner.Keyboard.SystemRepeatDirty = false;
        }
    }

    private static int MapDelayLevel(int delayMs)
    {
        int target = Math.Clamp(delayMs, 50, 2000);
        int bestLevel = 1;
        int bestDelta = int.MaxValue;
        for (int level = 0; level <= 3; level++)
        {
            int delta = Math.Abs(250 * (level + 1) - target);
            if (delta >= bestDelta) continue;
            bestDelta = delta;
            bestLevel = level;
        }
        return bestLevel;
    }

    private static int MapSpeedLevel(int intervalMs)
    {
        double target = 1000d / Math.Clamp(intervalMs, 5, 2000);
        int bestLevel = 31;
        double bestDelta = double.MaxValue;
        for (int level = 0; level <= 31; level++)
        {
            // Windows repeats roughly 2.5 to 30 characters per second across the 32 steps.
            double rate = 2.5 + level * 27.5 / 31;
            double delta = Math.Abs(rate - target);
            if (delta >= bestDelta) continue;
            bestDelta = delta;
            bestLevel = level;
        }
        return bestLevel;
    }

    public void Preview(KeySound sound, string? customFile = null)
    {
        if (!_enabled || !Volatile.Read(ref _settings).SoundEnabled || sound == KeySound.None) return;
        lock (_soundLock)
        {
            if (!_disposed) Play(sound, customFile);
        }
    }

    private nint OnKeyboardEvent(int code, nint message, nint data)
    {
        if (_disposed || !_enabled || code < 0) return NativeMethods.CallNextHookEx(_hook, code, message, data);
        NativeMethods.LowLevelKeyboardInput input = Marshal.PtrToStructure<NativeMethods.LowLevelKeyboardInput>(data);
        int key = (int)input.VirtualKey;
        bool keyDown = message == NativeMethods.WmKeyDown || message == NativeMethods.WmSysKeyDown;
        bool keyUp = message == NativeMethods.WmKeyUp || message == NativeMethods.WmSysKeyUp;
        KeyboardSettings settings = Volatile.Read(ref _settings);
        bool firstKeyDown;
        lock (_pressedKeys)
        {
            firstKeyDown = keyDown && _pressedKeys.Add(key);
            if (keyUp) _pressedKeys.Remove(key);
            if (firstKeyDown) TrackStandaloneConsoleLayoutSwitch(key);
        }

        if (firstKeyDown && settings.SoundEnabled && IsCharacterKey(key)) QueueCurrentLayoutSound();
        return NativeMethods.CallNextHookEx(_hook, code, message, data);
    }

    private void QueueCurrentLayoutSound()
    {
        if (!_enabled || !Volatile.Read(ref _settings).SoundEnabled || Interlocked.Exchange(ref _soundQueued, 1) != 0) return;
        nint foreground = NativeMethods.GetForegroundWindow();
        if (ProcessExclusions.IsWindowExcluded(foreground, _excluded))
        {
            Interlocked.Exchange(ref _soundQueued, 0);
            return;
        }
        _ = Task.Run(() =>
        {
            try
            {
                lock (_soundLock)
                {
                    KeyboardSettings settings = Volatile.Read(ref _settings);
                    if (!_disposed && _enabled && settings.SoundEnabled) PlayCurrentLayoutSound(settings);
                }
            }
            finally
            {
                Interlocked.Exchange(ref _soundQueued, 0);
            }
        });
    }

    private void PlayCurrentLayoutSound(KeyboardSettings settings)
    {
        nint foreground = NativeMethods.GetForegroundWindow();
        int language = NativeMethods.GetKeyboardLanguageId(foreground);
        bool russian = language == 0x0419;
        Play(russian ? settings.RussianSound : settings.EnglishSound,
            russian ? settings.RussianSoundFile : settings.EnglishSoundFile);
    }

    private void Play(KeySound sound, string? customFile = null)
    {
        switch (sound)
        {
            case KeySound.None: return;
            case KeySound.SystemAsterisk: SystemSounds.Asterisk.Play(); return;
            case KeySound.SystemBeep: SystemSounds.Beep.Play(); return;
            case KeySound.SystemExclamation: SystemSounds.Exclamation.Play(); return;
            case KeySound.SystemHand: SystemSounds.Hand.Play(); return;
            case KeySound.Custom:
                if (!string.IsNullOrWhiteSpace(customFile) && File.Exists(customFile))
                {
                    try
                    {
                        if (!_filePlayers.TryGetValue(customFile, out SoundPlayer? customPlayer))
                        {
                            customPlayer = new SoundPlayer(customFile);
                            customPlayer.Load();
                            _filePlayers.Add(customFile, customPlayer);
                        }
                        customPlayer.Stop();
                        customPlayer.Play();
                    }
                    catch (InvalidOperationException) { }
                    catch (IOException) { }
                }
                return;
        }
        SoundPlayer player = GetPlayer(sound);
        player.Stop();
        player.Play();
    }

    private SoundPlayer GetPlayer(KeySound sound)
    {
        if (_players.TryGetValue(sound, out SoundPlayer? player)) return player;
        player = new SoundPlayer(new MemoryStream(CreateWave(sound)));
        player.Load();
        _players.Add(sound, player);
        return player;
    }

    private static bool IsCharacterKey(int key) =>
        key is >= 0x30 and <= 0x5A or >= 0x60 and <= 0x6F or >= 0xBA and <= 0xE2 || key == 0x20;

    private void TrackStandaloneConsoleLayoutSwitch(int key)
    {
        bool shift = IsTrackedPressed(0x10, 0xA0, 0xA1);
        bool control = IsTrackedPressed(0x11, 0xA2, 0xA3);
        bool alt = IsTrackedPressed(0x12, 0xA4, 0xA5);
        bool windows = _pressedKeys.Contains(0x5B) || _pressedKeys.Contains(0x5C);
        bool winSpace = key == 0x20 && windows;
        bool modifierSwitch = shift && (control || alt) &&
            (IsKey(key, 0x10, 0xA0, 0xA1) || IsKey(key, 0x11, 0xA2, 0xA3) ||
             IsKey(key, 0x12, 0xA4, 0xA5));
        if (!winSpace && !modifierSwitch) return;

        NativeMethods.CycleStandaloneConsoleKeyboardLayout(
            NativeMethods.GetForegroundWindow(), winSpace && shift);
    }

    private bool IsTrackedPressed(int generic, int left, int right) =>
        _pressedKeys.Contains(generic) || _pressedKeys.Contains(left) || _pressedKeys.Contains(right);

    private static bool IsKey(int key, int generic, int left, int right) =>
        key == generic || key == left || key == right;

    private static byte[] CreateWave(KeySound sound)
    {
        (double frequency, int duration, double volume) = sound switch
        {
            KeySound.Click => (1250, 28, 0.65),
            KeySound.Mechanical => (760, 42, 0.75),
            _ => (980, 25, 0.50)
        };
        const int sampleRate = 22050;
        int samples = sampleRate * duration / 1000;
        using var stream = new MemoryStream(44 + samples * 2);
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8.ToArray()); writer.Write(36 + samples * 2); writer.Write("WAVEfmt "u8.ToArray());
        writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(sampleRate);
        writer.Write(sampleRate * 2); writer.Write((short)2); writer.Write((short)16);
        writer.Write("data"u8.ToArray()); writer.Write(samples * 2);
        for (int i = 0; i < samples; i++)
        {
            double envelope = Math.Pow(1d - i / (double)samples, 3);
            double sample = Math.Sin(2 * Math.PI * frequency * i / sampleRate) * envelope * volume;
            writer.Write((short)(sample * short.MaxValue));
        }
        return stream.ToArray();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_systemRepeatApplied)
        {
            NativeMethods.SetKeyboardDelayLevel(_systemDelayLevel);
            NativeMethods.SetKeyboardSpeed(_systemSpeed);
            _systemRepeatApplied = false;
        }
        if (_owner is not null) _owner.Keyboard.SystemRepeatDirty = false;
        if (_hook != 0) NativeMethods.UnhookWindowsHookEx(_hook);
        lock (_soundLock)
        {
            foreach (SoundPlayer player in _players.Values) player.Dispose();
            foreach (SoundPlayer player in _filePlayers.Values) player.Dispose();
            _players.Clear();
            _filePlayers.Clear();
        }
    }
}
