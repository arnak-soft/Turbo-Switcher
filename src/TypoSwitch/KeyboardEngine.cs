using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TypoSwitch;

internal sealed class KeyboardEngine : IDisposable
{
    private const int UndoWindowMs = 2500;

    private readonly BlockingCollection<Action> _jobs = new();
    private readonly object _sync = new();
    private Native.LowLevelKeyboardProc? _hookProc;
    private IntPtr _hook;
    private Thread? _worker;
    private AppConfig _config;
    private readonly WordMemory _memory;
    private Detector _detector;
    private HashSet<string> _ignored;
    public IntPtr SettingsWindow { get; set; }
    private IntPtr _inputWindow;
    private readonly HashSet<uint> _heldHotkeys = [];
    private int _inputSequence;
    private string _buffer = "";
    private Committed? _committed;
    private Correction? _pendingUndo;
    private long _pendingUndoAt;
    private bool _enabled = true;
    private HotkeyDef? _autoSwitchHotkey;
    private HotkeyDef? _hotkeyLastWord;
    private HotkeyDef? _hotkeySelection;

    public KeyboardEngine(AppConfig config, WordMemory memory)
    {
        _config = config;
        _memory = memory;
        _detector = CreateDetector(config);
        _ignored = ToSet(config.IgnoredProcesses);
        _autoSwitchHotkey = HotkeyDef.Parse(config.AutoSwitchHotkey);
        _hotkeyLastWord = HotkeyDef.Parse(config.HotkeyLastWord);
        _hotkeySelection = HotkeyDef.Parse(config.HotkeySelection);
    }

    public event Action? AutoSwitchToggleRequested;

    public bool Enabled
    {
        get => _enabled;
        set => _enabled = value;
    }

    public void Reload(AppConfig config)
    {
        lock (_sync)
        {
            _config = config;
            _detector = CreateDetector(config);
            _ignored = ToSet(config.IgnoredProcesses);
            _enabled = config.AutoSwitch;
            _autoSwitchHotkey = HotkeyDef.Parse(config.AutoSwitchHotkey);
            _hotkeyLastWord = HotkeyDef.Parse(config.HotkeyLastWord);
            _hotkeySelection = HotkeyDef.Parse(config.HotkeySelection);
        }
    }

    public void Start()
    {
        _worker = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Name = "TurboSwitch.Jobs",
        };
        _worker.Start();
        _hookProc = HookCallback;
        _hook = Native.SetWindowsHookEx(Native.WhKeyboardLl, _hookProc, IntPtr.Zero, 0);
        if (_hook == IntPtr.Zero)
            throw new InvalidOperationException("Не удалось установить хук клавиатуры.");
    }

    public void ConvertLastWord()
    {
        Snapshot snapshot;
        lock (_sync)
            snapshot = TakeSnapshot(rememberUndo: true);
        Enqueue(() => Hotkey(selection: false, snapshot));
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero)
        {
            Native.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
        _jobs.CompleteAdding();
        _worker?.Join(500);
        _jobs.Dispose();
    }

    private void WorkerLoop()
    {
        foreach (var job in _jobs.GetConsumingEnumerable())
        {
            try { job(); }
            catch (Exception ex)
            {
                AppLog.Error("Ошибка фоновой задачи", ex);
            }
        }
    }

    private void Enqueue(Action job)
    {
        if (!_jobs.IsAddingCompleted)
            _jobs.Add(job);
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode == Native.HcAction &&
                (wParam == Native.WmKeyDown || wParam == Native.WmSysKeyDown ||
                 wParam == Native.WmKeyUp || wParam == Native.WmSysKeyUp))
            {
                var kb = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                var injected = (kb.flags & Native.LlkfInjected) != 0 || kb.dwExtraInfo == Native.MagicExtra;
                if (!injected)
                {
                    if (wParam == Native.WmKeyUp || wParam == Native.WmSysKeyUp)
                    {
                        if (_heldHotkeys.Remove(kb.vkCode)) return 1;
                    }
                    else if (_heldHotkeys.Contains(kb.vkCode) || OnKey(kb))
                        return 1;
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Ошибка обработчика клавиатуры", ex);
        }

        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private bool OnKey(KBDLLHOOKSTRUCT kb)
    {
        lock (_sync)
        {
            var window = Native.GetForegroundWindow();
            if (window != _inputWindow || window == SettingsWindow)
            {
                _buffer = "";
                _committed = null;
                ClearPendingUndo();
                _inputWindow = window;
                if (window == SettingsWindow) return false;
            }
            if ((Keys)kb.vkCode is Keys.LControlKey or Keys.RControlKey or Keys.LShiftKey or
                Keys.RShiftKey or Keys.LMenu or Keys.RMenu or Keys.LWin or Keys.RWin)
                return false;

            Interlocked.Increment(ref _inputSequence);
            if (IsHotkey(_autoSwitchHotkey, kb))
            {
                _heldHotkeys.Add(kb.vkCode);
                ClearPendingUndo();
                AutoSwitchToggleRequested?.Invoke();
                return true; // swallow key to avoid side-effects
            }

            if (IsHotkey(_hotkeyLastWord, kb))
            {
                _heldHotkeys.Add(kb.vkCode);
                var snapshot = TakeSnapshot(rememberUndo: true);
                QueueManualHotkey(false, snapshot, window);
                return true;
            }

            if (IsHotkey(_hotkeySelection, kb))
            {
                _heldHotkeys.Add(kb.vkCode);
                var snapshot = TakeSnapshot();
                QueueManualHotkey(true, snapshot, window);
                return true;
            }

            if (Native.ModifierDown())
            {
                _buffer = "";
                _committed = null;
                ClearPendingUndo();
                return false;
            }

            var process = Native.ForegroundProcessName();
            if (process.Length > 0 && _ignored.Contains(process))
            {
                _buffer = "";
                ClearPendingUndo();
                return false;
            }

            if (kb.vkCode == Native.VkBack)
            {
                if (TryUndoAutoReplace())
                    return true;
                if (_buffer.Length > 0) _buffer = _buffer[..^1];
                else _committed = null;
                return false;
            }

            if (kb.vkCode == Native.VkEscape)
            {
                _buffer = "";
                _committed = null;
                ClearPendingUndo();
                return false;
            }

            var ch = Native.VkToChar(kb.vkCode, kb.scanCode);
            if (ch.Length == 0)
            {
                if (kb.vkCode is Native.VkTab or Native.VkReturn)
                    return FinishWord(kb.vkCode == Native.VkReturn ? "\n" : "\t");
                _buffer = "";
                _committed = null;
                // Стрелки, Delete и т.п. — курсор ушёл, отмена автозамены больше небезопасна.
                ClearPendingUndo();
                return false;
            }

            if (ch.Length == 1 && (Layouts.Convertible.Contains(ch[0]) || char.IsDigit(ch[0])))
            {
                _buffer += ch;
                _committed = null;
                ClearPendingUndo();
                return false;
            }

            if (ch is " " or "\t" or "\n" || kb.vkCode is Native.VkSpace or Native.VkTab or Native.VkReturn)
            {
                var delim = kb.vkCode == Native.VkReturn ? "\n" : kb.vkCode == Native.VkTab ? "\t" : ch;
                return FinishWord(delim);
            }

            return FinishWord(ch);
        }
    }

    private bool FinishWord(string delimiter)
    {
        var word = _buffer;
        _buffer = "";
        if (word.Length == 0)
        {
            _committed = null;
            ClearPendingUndo();
            return false;
        }

        if (!_enabled || !_config.AutoSwitch || Native.CapsOn())
        {
            _committed = new Committed(word, delimiter);
            ClearPendingUndo();
            RememberKept(word);
            return false;
        }

        var result = _detector.Analyze(word);
        if (!result.ShouldSwitch)
        {
            _committed = new Committed(word, delimiter);
            ClearPendingUndo();
            RememberKept(word);
            return false;
        }

        var converted = result.Converted;
        if (!Replace(word.Length, converted, delimiter))
        {
            _committed = null;
            ClearPendingUndo();
            return false;
        }
        _committed = new Committed(converted, delimiter);
        _pendingUndo = new Correction(word, converted, delimiter, Native.GetForegroundWindow());
        _pendingUndoAt = Environment.TickCount64;
        var sound = _config.Sound;
        var soundStyle = _config.SoundStyle;
        if (sound) Enqueue(() => SwitchSound.Play(true, soundStyle));
        return true;
    }

    private Snapshot TakeSnapshot(bool rememberUndo = false)
    {
        if (rememberUndo && _pendingUndo is { } corr)
            RememberUndo(corr.Original);
        ClearPendingUndo();
        if (_buffer.Length > 0)
        {
            var snap = new Snapshot(_buffer, "", 0, true);
            _buffer = "";
            return snap;
        }
        if (_committed is { } committed)
        {
            var snap = new Snapshot(committed.Word, committed.Delimiter, committed.Delimiter.Length, true);
            _committed = null;
            return snap;
        }
        return new Snapshot("", "", 0, false);
    }

    private void ClearPendingUndo() => _pendingUndo = null;

    private bool TryUndoAutoReplace()
    {
        if (!_config.UndoBackspace || _pendingUndo is not { } corr)
            return false;

        if (_buffer.Length > 0 ||
            Environment.TickCount64 - _pendingUndoAt > UndoWindowMs ||
            Native.GetForegroundWindow() != corr.Hwnd)
        {
            ClearPendingUndo();
            return false;
        }

        ClearPendingUndo();
        if (!Replace(corr.Converted.Length + corr.Delimiter.Length, corr.Original, corr.Delimiter))
        {
            _committed = null;
            return false;
        }
        _committed = new Committed(corr.Original, corr.Delimiter);
        RememberUndo(corr.Original);
        var sound = _config.Sound;
        var soundStyle = _config.SoundStyle;
        if (sound) Enqueue(() => SwitchSound.Play(true, soundStyle));
        return true;
    }

    private void QueueManualHotkey(bool selection, Snapshot snapshot, IntPtr window)
    {
        var sequence = Volatile.Read(ref _inputSequence);
        Enqueue(() =>
        {
            // Иначе удерживаемый Ctrl превращает Backspace в удаление целого слова.
            var start = Environment.TickCount64;
            while (Native.GetAsyncKeyState(Native.VkControl) < 0 ||
                   Native.GetAsyncKeyState(Native.VkShift) < 0 ||
                   Native.GetAsyncKeyState(Native.VkMenu) < 0 ||
                   Native.GetAsyncKeyState(Native.VkLwin) < 0 ||
                   Native.GetAsyncKeyState(Native.VkRwin) < 0)
            {
                if (Environment.TickCount64 - start >= 2000) return;
                Thread.Sleep(10);
            }
            if (sequence == Volatile.Read(ref _inputSequence) && Native.GetForegroundWindow() == window)
                Hotkey(selection, snapshot);
        });
    }

    private void Hotkey(bool selection, Snapshot snapshot)
    {
        if (selection || !snapshot.HasWord)
        {
            ConvertSelection();
            return;
        }

        if (Replace(snapshot.Word.Length + snapshot.ExtraBackspaces, Layouts.Invert(snapshot.Word), snapshot.Delimiter))
            SwitchSound.Play(_config.Sound, _config.SoundStyle);
    }

    private static bool Replace(int deleteCount, string converted, string delimiter)
    {
        if (!Native.ReplaceText(deleteCount, converted + delimiter)) return false;
        Native.SwitchToScript(converted);
        return true;
    }

    private static void ConvertSelection()
    {
        Thread.Sleep(20);
        Native.SendCtrl(Native.VkC);
        Thread.Sleep(80);
        var text = Native.GetClipboardText();
        if (string.IsNullOrWhiteSpace(text)) return;
        var converted = Layouts.Invert(text);
        if (converted == text) return;
        Native.SetClipboardText(converted);
        Thread.Sleep(20);
        Native.SendCtrl(Native.VkV);
        Native.SwitchToScript(converted);
    }

    private Detector CreateDetector(AppConfig config)
    {
        IEnumerable<string> exceptions = config.Exceptions;
        IEnumerable<string>? known = null;
        if (config.LearnWords)
        {
            exceptions = config.Exceptions.Concat(_memory.LearnedExceptions);
            known = _memory.LearnedWords;
        }

        return new Detector(config.MinWordLength, extraExceptions: exceptions, extraKnownWords: known);
    }

    private void RememberKept(string word)
    {
        if (!_config.LearnWords) return;
        try
        {
            Remember(_memory.RecordKeptWord(word, _config.MinWordLength));
        }
        catch (Exception ex)
        {
            AppLog.Error($"Не удалось запомнить слово «{word}»", ex);
        }
    }

    private void RememberUndo(string original)
    {
        if (!_config.LearnWords) return;
        try
        {
            Remember(_memory.RecordUndo(original, _config.UndoLearnAfter));
        }
        catch (Exception ex)
        {
            AppLog.Error($"Не удалось запомнить отмену «{original}»", ex);
        }
    }

    private void Remember(MemoryUpdate update)
    {
        if (update == MemoryUpdate.None) return;
        if (update == MemoryUpdate.Learned)
            _detector = CreateDetector(_config);
        Enqueue(() => _memory.Save());
    }

    private static HashSet<string> ToSet(IEnumerable<string> items) =>
        items.Select(p => p.Trim().ToLowerInvariant()).Where(p => p.Length > 0).ToHashSet();

    private readonly record struct Committed(string Word, string Delimiter);
    private readonly record struct Correction(string Original, string Converted, string Delimiter, IntPtr Hwnd);
    private readonly record struct Snapshot(string Word, string Delimiter, int ExtraBackspaces, bool HasWord);

    internal readonly record struct HotkeyDef(Keys Key, bool Ctrl, bool Alt, bool Shift, bool Win)
    {
        public static HotkeyDef? Parse(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            var s = raw.Trim();
            if (s.Equals("none", StringComparison.OrdinalIgnoreCase) ||
                s.Equals("disable", StringComparison.OrdinalIgnoreCase))
                return null;

            var parts = s.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
                return null;

            var ctrl = false;
            var alt = false;
            var shift = false;
            var win = false;
            string? keyToken = null;

            foreach (var p in parts)
            {
                var t = p.Trim();
                if (t.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) || t.Equals("Control", StringComparison.OrdinalIgnoreCase))
                    ctrl = true;
                else if (t.Equals("Alt", StringComparison.OrdinalIgnoreCase))
                    alt = true;
                else if (t.Equals("Shift", StringComparison.OrdinalIgnoreCase))
                    shift = true;
                else if (t.Equals("Win", StringComparison.OrdinalIgnoreCase) || t.Equals("Windows", StringComparison.OrdinalIgnoreCase) || t.Equals("Meta", StringComparison.OrdinalIgnoreCase))
                    win = true;
                else
                    keyToken = t;
            }

            if (keyToken is null)
                return null;

            // Normalise common aliases to Keys names.
            var upper = keyToken.ToUpperInvariant();
            if (upper is "SCROLLLOCK" or "SCROLL")
                keyToken = "Scroll";
            else if (upper is "ESC" or "ESCAPE")
                keyToken = "Escape";

            if (!Enum.TryParse(keyToken, ignoreCase: true, out Keys key))
                return null;

            // Это основной VK-код, а не модификатор.
            // Если пользователь введёт что-то вроде "Ctrl" без основной клавиши — вернём null.
            if (key == Keys.ControlKey || key == Keys.Menu || key == Keys.ShiftKey || key == Keys.LWin || key == Keys.RWin)
                return null;

            return new HotkeyDef(key, ctrl, alt, shift, win);
        }
    }

    private bool IsHotkey(HotkeyDef? hotkey, KBDLLHOOKSTRUCT kb)
    {
        if (hotkey is not { } hk)
            return false;

        if ((int)kb.vkCode != (int)hk.Key)
            return false;

        if (hk.Ctrl != Native.KeyDown(Native.VkControl))
            return false;
        if (hk.Alt != Native.KeyDown(Native.VkMenu))
            return false;
        if (hk.Shift != Native.KeyDown(Native.VkShift))
            return false;
        if (hk.Win != (Native.KeyDown(Native.VkLwin) || Native.KeyDown(Native.VkRwin)))
            return false;

        return true;
    }
}
