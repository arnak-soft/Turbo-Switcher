namespace TypoSwitch;

internal sealed class SettingsForm : Form
{
    private readonly CheckBox _auto = new();
    private readonly CheckBox _undoBackspace = new();
    private readonly CheckBox _learnWords = new();
    private readonly CheckBox _sound = new();
    private readonly ComboBox _soundStyle = new();
    private readonly Button _soundPreview = new();
    private readonly CheckBox _startup = new();
    private readonly CheckBox _checkUpdates = new();
    private readonly Button _checkUpdatesButton = new();
    private readonly NumericUpDown _minLength = new();
    private readonly TextBox _exceptions = new();
    private readonly Label _learnedInfo = new();
    private readonly Button _clearMemory = new();
    private readonly TextBox _ignored = new();
    private readonly TextBox _hotkeyText = new();
    private readonly Button _hotkeyButton = new();
    private readonly Label _hotkeyInfo = new();
    private readonly TextBox _lastWordText = new();
    private readonly Button _lastWordButton = new();
    private readonly Label _lastWordInfo = new();
    private readonly TextBox _selectionText = new();
    private readonly Button _selectionButton = new();
    private readonly Label _selectionInfo = new();
    private readonly Label _keysInfo = new();
    private bool _capturingHotkey;
    private HotkeyTarget _hotkeyTarget;
    private string _hotkeyDraft;
    private string _lastWordDraft;
    private string _selectionDraft;
    private readonly AppConfig _config;
    private readonly WordMemory _memory;
    private readonly Action? _memoryCleared;
    private readonly Func<IWin32Window, Task>? _checkUpdatesManual;

    private enum HotkeyTarget
    {
        AutoSwitch,
        LastWord,
        Selection
    }

    public SettingsForm(
        AppConfig config,
        Func<IWin32Window, Task>? checkUpdatesManual = null,
        WordMemory? memory = null,
        Action? memoryCleared = null)
    {
        _config = config;
        _memory = memory ?? new WordMemory();
        _memoryCleared = memoryCleared;
        _checkUpdatesManual = checkUpdatesManual;
        _hotkeyDraft = config.AutoSwitchHotkey;
        _lastWordDraft = config.HotkeyLastWord;
        _selectionDraft = config.HotkeySelection;
        _hotkeyTarget = HotkeyTarget.AutoSwitch;
        Text = "Turbo Switcher — настройки";
        Font = new Font("Segoe UI", 10);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(480, 578);
        AutoScaleMode = AutoScaleMode.Font;
        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (!_capturingHotkey) return;
            CaptureHotkey(e);
        };

        var intro = new Label
        {
            Text = "Исправляет слово, если вы печатали не в той раскладке.",
            AutoSize = false,
            Location = new Point(16, 16),
            Size = new Size(428, 24),
        };

        ConfigureCheck(_auto, "Автоматически исправлять раскладку", 48, config.AutoSwitch);
        ConfigureCheck(_undoBackspace, "Отменять автозамену клавишей Backspace", 80, config.UndoBackspace);
        ConfigureCheck(_learnWords, "Запоминать частые слова и отмены автозамены", 112, config.LearnWords);

        ConfigureCheck(_sound, "Звук при исправлении", 144, config.Sound);

        _soundStyle.DropDownStyle = ComboBoxStyle.DropDownList;
        _soundStyle.Items.AddRange(["Стандартный Windows", "Turbo Switcher"]);
        _soundStyle.SelectedIndex = config.SoundStyle == SwitchSound.Custom ? 1 : 0;
        _soundStyle.Location = new Point(36, 172);
        _soundStyle.Size = new Size(250, 27);
        _soundStyle.Enabled = config.Sound;

        _soundPreview.Text = "Прослушать";
        _soundPreview.Location = new Point(296, 170);
        _soundPreview.Size = new Size(110, 30);
        _soundPreview.Enabled = config.Sound;
        _soundPreview.Click += (_, _) => PreviewSound();

        _sound.CheckedChanged += (_, _) =>
        {
            _soundStyle.Enabled = _soundPreview.Enabled = _sound.Checked;
        };

        ConfigureCheck(_startup, "Запускать вместе с Windows", 212, config.RunAtStartup);
        ConfigureCheck(_checkUpdates, "Проверять обновления", 244, config.CheckUpdates);

        _checkUpdatesButton.Text = "Проверить";
        _checkUpdatesButton.Location = new Point(296, 240);
        _checkUpdatesButton.Size = new Size(110, 30);
        _checkUpdatesButton.Enabled = _checkUpdatesManual is not null;
        _checkUpdatesButton.Click += async (_, _) =>
        {
            if (_checkUpdatesManual is null) return;
            _checkUpdatesButton.Enabled = false;
            _checkUpdatesButton.Text = "Проверяем…";
            try
            {
                await _checkUpdatesManual(this);
            }
            finally
            {
                _checkUpdatesButton.Enabled = true;
                _checkUpdatesButton.Text = "Проверить";
            }
        };

        var minLabel = new Label
        {
            Text = "Минимальная длина слова:",
            AutoSize = true,
            Location = new Point(16, 282),
        };
        _minLength.Location = new Point(250, 278);
        _minLength.Size = new Size(60, 27);
        _minLength.Minimum = 2;
        _minLength.Maximum = 8;
        _minLength.Value = Math.Clamp(config.MinWordLength, 2, 8);

        var exLabel = new Label { Text = "Исключения (через запятую):", AutoSize = true, Location = new Point(16, 322) };
        _exceptions.Location = new Point(16, 346);
        _exceptions.Size = new Size(428, 27);
        _exceptions.Text = string.Join(", ", config.Exceptions);

        _learnedInfo.AutoSize = false;
        _learnedInfo.Location = new Point(16, 376);
        _learnedInfo.Size = new Size(310, 22);
        _learnedInfo.ForeColor = SystemColors.GrayText;

        _clearMemory.Text = "Сбросить";
        _clearMemory.Location = new Point(334, 372);
        _clearMemory.Size = new Size(110, 28);
        _clearMemory.Click += (_, _) =>
        {
            _memory.Clear();
            RefreshLearned();
            _memoryCleared?.Invoke();
        };
        RefreshLearned();

        var ignLabel = new Label { Text = "Не работать в процессах (chrome.exe, …):", AutoSize = true, Location = new Point(16, 408) };
        _ignored.Location = new Point(16, 432);
        _ignored.Size = new Size(428, 27);
        _ignored.Text = string.Join(", ", config.IgnoredProcesses);

        _hotkeyInfo.Text = "Горячая клавиша (вкл/выкл):";
        _hotkeyInfo.AutoSize = false;
        _hotkeyInfo.Location = new Point(16, 24);
        _hotkeyInfo.Size = new Size(200, 30);
        _hotkeyInfo.TextAlign = ContentAlignment.MiddleLeft;

        _hotkeyText.ReadOnly = true;
        _hotkeyText.Location = new Point(220, 24);
        _hotkeyText.Size = new Size(120, 27);
        _hotkeyText.Text = FormatHotkey(_hotkeyDraft);

        _hotkeyButton.Text = "Изменить";
        _hotkeyButton.Location = new Point(348, 22);
        _hotkeyButton.Size = new Size(96, 30);
        _hotkeyButton.Click += (_, _) =>
        {
            EndCapture();
            _hotkeyTarget = HotkeyTarget.AutoSwitch;
            _capturingHotkey = true;
            _hotkeyText.Text = "Нажмите…";
            _hotkeyText.Focus();
        };

        _lastWordInfo.AutoSize = false;
        _lastWordInfo.Location = new Point(16, 68);
        _lastWordInfo.Size = new Size(200, 30);
        _lastWordInfo.Text = "Последнее слово:";
        _lastWordInfo.TextAlign = ContentAlignment.MiddleLeft;

        _lastWordText.ReadOnly = true;
        _lastWordText.Location = new Point(220, 68);
        _lastWordText.Size = new Size(120, 27);
        _lastWordText.Text = FormatHotkey(_lastWordDraft);

        _lastWordButton.Text = "Изменить";
        _lastWordButton.Location = new Point(348, 66);
        _lastWordButton.Size = new Size(96, 30);
        _lastWordButton.Click += (_, _) =>
        {
            EndCapture();
            _hotkeyTarget = HotkeyTarget.LastWord;
            _capturingHotkey = true;
            _lastWordText.Text = "Нажмите…";
            _lastWordText.Focus();
        };

        _selectionInfo.AutoSize = false;
        _selectionInfo.Location = new Point(16, 112);
        _selectionInfo.Size = new Size(200, 30);
        _selectionInfo.Text = "Выделенный текст:";
        _selectionInfo.TextAlign = ContentAlignment.MiddleLeft;

        _selectionText.ReadOnly = true;
        _selectionText.Location = new Point(220, 112);
        _selectionText.Size = new Size(120, 27);
        _selectionText.Text = FormatHotkey(_selectionDraft);

        _selectionButton.Text = "Изменить";
        _selectionButton.Location = new Point(348, 110);
        _selectionButton.Size = new Size(96, 30);
        _selectionButton.Click += (_, _) =>
        {
            EndCapture();
            _hotkeyTarget = HotkeyTarget.Selection;
            _capturingHotkey = true;
            _selectionText.Text = "Нажмите…";
            _selectionText.Focus();
        };

        _keysInfo.AutoSize = false;
        _keysInfo.Location = new Point(16, 156);
        _keysInfo.Size = new Size(428, 60);
        _keysInfo.Text = "Нажмите «Изменить», затем сочетание клавиш. Esc отменяет запись, Delete отключает выбранное действие.";

        var save = new Button { Text = "Сохранить", Size = new Size(110, 32), Location = new Point(354, 532) };
        var cancel = new Button { Text = "Отмена", Size = new Size(110, 32), Location = new Point(234, 532), DialogResult = DialogResult.Cancel };
        var folder = new Button { Text = "Папка настроек", Size = new Size(140, 32), Location = new Point(16, 532) };
        folder.Click += (_, _) =>
        {
            Directory.CreateDirectory(AppConfig.DirectoryPath);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = AppConfig.DirectoryPath,
                UseShellExecute = true,
            });
        };

        save.Click += (_, _) =>
        {
            var bindings = new[] { _hotkeyDraft, _lastWordDraft, _selectionDraft }
                .Select(KeyboardEngine.HotkeyDef.Parse).Where(binding => binding.HasValue);
            if (bindings.Distinct().Count() != bindings.Count())
            {
                MessageBox.Show(this, "Выберите разные сочетания для каждого действия.", Text);
                return;
            }
            Apply();
            DialogResult = DialogResult.OK;
        };
        AcceptButton = save;
        CancelButton = cancel;

        var general = new TabPage("Общие");
        general.Controls.AddRange([intro, _auto, _undoBackspace, _learnWords, _sound, _soundStyle, _soundPreview, _startup, _checkUpdates, _checkUpdatesButton, minLabel, _minLength, exLabel, _exceptions, _learnedInfo, _clearMemory, ignLabel, _ignored]);
        var keys = new TabPage("Горячие клавиши");
        keys.Controls.AddRange([_hotkeyInfo, _hotkeyText, _hotkeyButton, _lastWordInfo, _lastWordText, _lastWordButton, _selectionInfo, _selectionText, _selectionButton, _keysInfo]);
        var tabs = new TabControl { Location = new Point(6, 6), Size = new Size(468, 514) };
        tabs.TabPages.AddRange([general, keys]);
        tabs.SelectedIndexChanged += (_, _) => EndCapture();
        Controls.AddRange([tabs, save, cancel, folder]);
    }

    private void EndCapture()
    {
        _capturingHotkey = false;
        _hotkeyText.Text = FormatHotkey(_hotkeyDraft);
        _lastWordText.Text = FormatHotkey(_lastWordDraft);
        _selectionText.Text = FormatHotkey(_selectionDraft);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (!_capturingHotkey)
            return base.ProcessCmdKey(ref msg, keyData);
        CaptureHotkey(new KeyEventArgs(keyData));
        return true;
    }

    private void CaptureHotkey(KeyEventArgs e)
    {
        e.SuppressKeyPress = true;
        var key = e.KeyCode;
        var win = Native.KeyDown(Native.VkLwin) || Native.KeyDown(Native.VkRwin);
        var plain = e.Modifiers == Keys.None && !win;
        if (plain && key == Keys.Escape)
        {
            EndCapture();
            return;
        }

        var isModifierOnly =
            key == Keys.ControlKey ||
            key == Keys.ShiftKey ||
            key == Keys.Menu ||
            key == Keys.LMenu ||
            key == Keys.RMenu ||
            key == Keys.LControlKey ||
            key == Keys.RControlKey ||
            key == Keys.LShiftKey ||
            key == Keys.RShiftKey ||
            key == Keys.LWin ||
            key == Keys.RWin;

        if (isModifierOnly)
        {
            return;
        }

        var parts = new List<string>(4);
        if (e.Control) parts.Add("Ctrl");
        if (e.Alt) parts.Add("Alt");
        if (e.Shift) parts.Add("Shift");

        if (win)
            parts.Add("Win");

        parts.Add(key.ToString());
        var draft = plain && key == Keys.Delete ? "" : string.Join("+", parts);

        switch (_hotkeyTarget)
        {
            case HotkeyTarget.AutoSwitch: _hotkeyDraft = draft; break;
            case HotkeyTarget.LastWord: _lastWordDraft = draft; break;
            case HotkeyTarget.Selection: _selectionDraft = draft; break;
        }
        EndCapture();
    }

    private static string FormatHotkey(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "—";

        var parts = raw.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            if (p.Equals("Scroll", StringComparison.OrdinalIgnoreCase))
                parts[i] = "Scroll Lock";
            else if (p.Equals("Pause", StringComparison.OrdinalIgnoreCase))
                parts[i] = "Pause";
            else if (p.Equals("Escape", StringComparison.OrdinalIgnoreCase) || p.Equals("Esc", StringComparison.OrdinalIgnoreCase))
                parts[i] = "Esc";
        }
        return string.Join("+", parts);
    }

    private void ConfigureCheck(CheckBox box, string text, int top, bool value)
    {
        box.Text = text;
        box.AutoSize = true;
        box.Location = new Point(16, top);
        box.Checked = value;
    }

    private void Apply()
    {
        _config.AutoSwitch = _auto.Checked;
        _config.UndoBackspace = _undoBackspace.Checked;
        _config.LearnWords = _learnWords.Checked;
        _config.AutoSwitchHotkey = _hotkeyDraft;
        _config.HotkeyLastWord = _lastWordDraft;
        _config.HotkeySelection = _selectionDraft;
        _config.Sound = _sound.Checked;
        _config.SoundStyle = _soundStyle.SelectedIndex == 1 ? SwitchSound.Custom : SwitchSound.Windows;
        _config.RunAtStartup = _startup.Checked;
        _config.CheckUpdates = _checkUpdates.Checked;
        _config.MinWordLength = (int)_minLength.Value;
        _config.Exceptions = Split(_exceptions.Text);
        _config.IgnoredProcesses = Split(_ignored.Text);
        _config.Save();
        StartupShortcut.Apply(_config.RunAtStartup);
    }

    private void RefreshLearned()
    {
        var summary = _memory.Summary();
        _learnedInfo.Text = summary.Length == 0
            ? $"После {_config.UndoLearnAfter} отмен слово запомнится само."
            : $"Запомненные: {summary}";
        _clearMemory.Enabled = _memory.HasLearned;
    }

    private void PreviewSound()
    {
        if (!_sound.Checked) return;
        var style = _soundStyle.SelectedIndex == 1 ? SwitchSound.Custom : SwitchSound.Windows;
        SwitchSound.Play(true, style);
    }

    private static List<string> Split(string text) =>
        text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
}
