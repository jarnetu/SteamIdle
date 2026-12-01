using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SteamIdle
{
    internal sealed class MainWindow : Form
    {
        internal const string WindowTitle = "Steam Idle";
        private const int TrayTextLimit = 63;
        private static readonly Color Ink = IdleTheme.Ink;
        private static readonly Color Muted = IdleTheme.Muted;
        private static readonly Color Accent = IdleTheme.Accent;
        private static readonly Color Alert = IdleTheme.Alert;

        private readonly IdleLibrary _library = new IdleLibrary();
        private readonly TextBox _search = new TextBox();
        private readonly TextBox _appId = new TextBox();
        private readonly Label _gameCount = LabelFor("");
        private readonly Label _session = LabelFor("");
        private readonly Label _message = LabelFor("");
        private readonly Label _savedLabel = LabelFor("");
        private readonly Label _emptyLibrary = LabelFor("");
        private readonly Button _refresh = ButtonFor("Обновить");
        private readonly Button _selectAll = ButtonFor("Выбрать всё");
        private readonly Button _start = ButtonFor("Запустить выбранные", ButtonTone.Primary);
        private readonly Button _stop = ButtonFor("Остановить все");
        private readonly Button _add = ButtonFor("Добавить", ButtonTone.Lavender);
        private readonly Button _unlock = ButtonFor("Открыть все", ButtonTone.Lavender);
        private readonly Button _clear = ButtonFor("Сбросить всё", ButtonTone.Blush);
        private readonly LinkLabel _achievementAction = new LinkLabel { AutoSize = true, Anchor = AnchorStyles.Right };
        private readonly Timer _timer = new Timer { Interval = 500 };
        private readonly NotifyIcon _trayIcon;
        private readonly ContextMenuStrip _trayMenu;
        private readonly ToolStripMenuItem _trayGames = new ToolStripMenuItem("Запущенные игры");
        private readonly Icon _appIcon;
        private readonly Icon _trayAppIcon;
        private readonly System.Threading.EventWaitHandle _showRequest;
        private readonly bool _startedWithWindows;

        private List<SteamGame> _games = new List<SteamGame>();
        private readonly Dictionary<uint, SteamGame> _manual = new Dictionary<uint, SteamGame>();
        private readonly HashSet<uint> _checked = new HashSet<uint>();
        private readonly HashSet<uint> _desiredSessions = new HashSet<uint>();
        private readonly Dictionary<uint, ActiveSession> _sessions = new Dictionary<uint, ActiveSession>();
        private readonly List<string> _achievementResults = new List<string>();
        private Process _connecting;
        private Process _temporary;
        private SavedSession _saved;
        private SteamContext _sessionContext;
        private bool _reconnectPending;
        private DateTime _nextReconnectCheck;
        private bool _loading, _busy, _writing, _closing, _autoPending, _steamLaunchTried, _updatingList;
        private DateTime _nextAutoCheck;
        private DateTime _autoRetryUntil;
        private FormWindowState _restoreState = FormWindowState.Normal;
        private bool _restoringFromTray;
        private bool _stopAchievements;

        internal MainWindow(bool startup, System.Threading.EventWaitHandle showRequest = null)
        {
            _showRequest = showRequest;
            _startedWithWindows = startup;
            Text = WindowTitle;
            StartPosition = FormStartPosition.CenterScreen;
            IdleTheme.StyleWindow(this);
            ClientSize = new Size(1018, 704);
            MinimumSize = new Size(832, 657);
            _appIcon = IdleTheme.LoadBrandIcon(SystemInformation.IconSize);
            _trayAppIcon = IdleTheme.LoadBrandIcon(SystemInformation.SmallIconSize);
            Icon = _appIcon;
            _trayMenu = new ContextMenuStrip { Font = IdleTheme.Body, ForeColor = Ink, BackColor = IdleTheme.Surface,
                Renderer = new ToolStripProfessionalRenderer(new IdleMenuColors()) };
            _trayMenu.Items.Add("Открыть Steam Idle", null, (sender, e) => RestoreFromTray());
            _trayMenu.Items.Add(_trayGames);
            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add("Выход", null, (sender, e) => Close());
            _trayMenu.Opening += (sender, e) => PopulateTrayGames();
            _trayIcon = new NotifyIcon { Icon = _trayAppIcon, ContextMenuStrip = _trayMenu };
            _trayIcon.MouseDoubleClick += (sender, e) => { if (e.Button == MouseButtons.Left) RestoreFromTray(); };
            _saved = Settings.LoadSession();
            _autoPending = CanRestoreSavedSession();
            if (startup)
                WindowState = FormWindowState.Minimized;

            if (_saved != null)
            {
                foreach (var game in _saved.Games)
                {
                    _manual[game.AppId] = game;
                    _checked.Add(game.AppId);
                }
            }
            Controls.Add(BuildLayout());
            _search.TextChanged += (sender, e) => FilterLibrary();
            _appId.TextChanged += (sender, e) => UpdateControls();
            _appId.KeyDown += (sender, e) =>
            {
                if (e.KeyCode == Keys.Enter && _add.Enabled)
                {
                    e.SuppressKeyPress = true;
                    _add.PerformClick();
                }
            };
            _library.SelectedIndexChanged += (sender, e) => { if (!_updatingList) UpdateControls(); };
            _library.ItemChecked += (sender, e) =>
            {
                if (_updatingList)
                    return;
                uint id = ((SteamGame)e.Item.Tag).AppId;
                if (e.Item.Checked)
                    _checked.Add(id);
                else
                    _checked.Remove(id);
                UpdateControls();
            };
            _add.Click += (sender, e) => AddGame();
            _refresh.Click += async (sender, e) => await RefreshAsync();
            _selectAll.Click += (sender, e) => ToggleAllGames();
            _start.Click += async (sender, e) =>
            {
                _autoPending = false;
                _autoRetryUntil = DateTime.MinValue;
                var targets = _checked.Where(id => !_sessions.ContainsKey(id)).ToArray();
                await StartAsync(targets, false);
            };
            _stop.Click += async (sender, e) => await StopAsync();
            _unlock.Click += async (sender, e) => await ChangeAchievementsAsync(true);
            _clear.Click += async (sender, e) => await ChangeAchievementsAsync(false);
            _achievementAction.LinkClicked += (sender, e) =>
            {
                if (_writing) RequestAchievementStop();
                else ShowAchievementResults();
            };
            _timer.Tick += async (sender, e) => await TickAsync();
            Shown += async (sender, e) =>
            {
                if (WindowState == FormWindowState.Minimized)
                    MinimizeToTray();
                _timer.Start();
                if (!_autoPending)
                    await RefreshAsync();
                else
                    SetMessage("Ожидаю входа в Steam для восстановления сессии.", false);
            };
            FormClosing += OnClosing;
            FilterLibrary();
            UpdateControls();
        }

        private bool CanRestoreSavedSession()
        {
            return _saved != null && (!_startedWithWindows || Settings.StartsWithWindows());
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (_restoringFromTray)
                return;
            if (WindowState != FormWindowState.Minimized)
                _restoreState = WindowState;
            else if (Visible && !_closing && _trayIcon != null)
                MinimizeToTray();
        }

        private void MinimizeToTray()
        {
            UpdateTrayText();
            _trayIcon.Visible = true;
            Hide();
        }

        private void RestoreFromTray()
        {
            if (_closing || _restoringFromTray)
                return;

            _restoringFromTray = true;
            try
            {
                Show();
                WindowState = _restoreState;
                _trayIcon.Visible = false;
                Activate();
            }
            finally { _restoringFromTray = false; }
        }

        private IEnumerable<string> RunningGameNames()
        {
            return _sessions.Values.OrderBy(session => session.Game.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(session => session.Game.AppId).Select(session => session.Game.Name);
        }

        private void UpdateTrayText()
        {
            if (_closing)
                return;
            string text = _reconnectPending && _sessions.Count == 0 ? WindowTitle + " · Ожидаю Steam" :
                TrayText(RunningGameNames().ToArray());
            if (_trayIcon.Text != text)
                _trayIcon.Text = text;
        }

        private void PopulateTrayGames()
        {
            foreach (var item in _trayGames.DropDownItems.Cast<ToolStripItem>().ToArray())
                item.Dispose();
            foreach (string name in RunningGameNames())
                _trayGames.DropDownItems.Add(new ToolStripMenuItem(name.Replace("&", "&&")) { Enabled = false });
            _trayGames.Enabled = _trayGames.DropDownItems.Count > 0;
        }

        internal static string TrayText(string[] gameNames)
        {
            if (gameNames.Length == 0)
                return WindowTitle + " · Нет запущенных игр";

            var names = gameNames.Select(name => name.Replace('\r', ' ').Replace('\n', ' ').Trim()).ToArray();
            string full = String.Join(", ", names);
            if (full.Length <= TrayTextLimit)
                return full;

            string suffix = MoreGames(names.Length - 1);
            int titleLimit = TrayTextLimit - suffix.Length;
            if (names[0].Length > titleLimit)
                return ShortenTitle(names[0], titleLimit) + suffix;

            string preview = names[0];
            for (int i = 1; i < names.Length - 1; ++i)
            {
                string more = MoreGames(names.Length - i - 1);
                if (preview.Length + 2 + names[i].Length + more.Length > TrayTextLimit)
                    break;
                preview += ", " + names[i];
                suffix = more;
            }
            return preview + suffix;
        }

        private static string MoreGames(int count)
        {
            return count == 0 ? "" : " · +" + count.ToString(CultureInfo.InvariantCulture);
        }

        private static string ShortenTitle(string title, int limit)
        {
            int end = StringInfo.ParseCombiningCharacters(title).Last(index => index < limit);
            return title.Substring(0, end).TrimEnd() + "…";
        }

        private Control BuildLayout()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
                Padding = new Padding(22, 16, 22, 16), Margin = Padding.Empty };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 107));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 96));
            root.Controls.Add(BuildHeader(), 0, 0);

            var content = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 289));
            content.Controls.Add(BuildLibrary(), 0, 0);
            content.Controls.Add(BuildActions(), 1, 0);
            root.Controls.Add(content, 0, 1);
            root.Controls.Add(BuildStatus(), 0, 2);
            return root;
        }

        private Control BuildHeader()
        {
            var header = new IdleCard(1, IdleTheme.Lavender, true) { ColumnCount = 3, Padding = new Padding(18, 10, 18, 10),
                Margin = new Padding(0, 0, 0, 14) };
            header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 73));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var brand = new IdleBrand { Size = new Size(59, 59), Anchor = AnchorStyles.Left, Margin = Padding.Empty };
            var words = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2,
                Margin = new Padding(2, 3, 0, 0) };
            words.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
            words.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            words.Controls.Add(IdleTheme.Label(WindowTitle, IdleTheme.Wordmark, Ink, ContentAlignment.BottomLeft), 0, 0);
            words.Controls.Add(IdleTheme.Label("Управление сессиями и достижениями", IdleTheme.Body, Muted, ContentAlignment.TopLeft), 0, 1);
            var settings = ButtonFor("Настройки");
            settings.Anchor = AnchorStyles.Right;
            settings.Margin = Padding.Empty;
            settings.Click += (sender, e) => ShowSettings();
            header.Controls.Add(brand, 0, 0);
            header.Controls.Add(words, 1, 0);
            header.Controls.Add(settings, 2, 0);
            return header;
        }

        private Control BuildLibrary()
        {
            var libraryCard = new IdleCard(3, IdleTheme.Surface) { Padding = new Padding(16, 11, 16, 13),
                Margin = new Padding(0, 0, 13, 0) };
            libraryCard.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
            libraryCard.RowStyles.Add(new RowStyle(SizeType.Absolute, 47));
            libraryCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var libraryHeader = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            libraryHeader.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            libraryHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            libraryHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 212));
            libraryHeader.Controls.Add(SectionTitle("Библиотека Steam"), 0, 0);
            _gameCount.Font = IdleTheme.Small;
            _gameCount.ForeColor = Muted;
            _gameCount.TextAlign = ContentAlignment.MiddleRight;
            libraryHeader.Controls.Add(_gameCount, 1, 0);
            libraryCard.Controls.Add(libraryHeader, 0, 0);

            var tools = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 1, ColumnCount = 3, Margin = new Padding(0, 2, 0, 7) };
            tools.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            tools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            tools.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            tools.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _search.AccessibleName = "Поиск игр по названию или App ID";
            var searchField = TextField(_search, "Название игры или App ID");
            searchField.Margin = new Padding(0, 0, 8, 0);
            _selectAll.Margin = new Padding(0, 0, 7, 0);
            _refresh.Margin = Padding.Empty;
            tools.Controls.Add(searchField, 0, 0);
            tools.Controls.Add(_selectAll, 1, 0);
            tools.Controls.Add(_refresh, 2, 0);
            libraryCard.Controls.Add(tools, 0, 1);

            _library.Dock = DockStyle.Fill;
            _library.View = View.Details;
            _library.FullRowSelect = true;
            _library.CheckBoxes = true;
            _library.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            _library.MultiSelect = false;
            _library.HideSelection = false;
            _library.Margin = Padding.Empty;
            _library.AccessibleName = "Игры из локальной библиотеки Steam";
            _library.Columns.Add("Игра", 345);
            _library.Columns.Add("App ID", 92, HorizontalAlignment.Right);
            _library.Columns.Add("Состояние", 108);
            _library.Resize += (sender, e) => FitLibraryColumns();
            var listBox = new Panel { Dock = DockStyle.Fill, BackColor = IdleTheme.Surface, Margin = Padding.Empty };
            listBox.Controls.Add(_library);
            _emptyLibrary.Dock = DockStyle.Fill;
            _emptyLibrary.TextAlign = ContentAlignment.MiddleCenter;
            _emptyLibrary.Font = IdleTheme.Body;
            _emptyLibrary.ForeColor = Muted;
            _emptyLibrary.BackColor = IdleTheme.Surface;
            listBox.Controls.Add(_emptyLibrary);
            _emptyLibrary.BringToFront();
            libraryCard.Controls.Add(listBox, 0, 2);
            return libraryCard;
        }

        private void FitLibraryColumns()
        {
            int viewport = Math.Min(_library.ClientSize.Width, _library.Width - SystemInformation.VerticalScrollBarWidth);
            int name = Math.Max(105, viewport - _library.Columns[1].Width - _library.Columns[2].Width - 4);
            if (_library.Columns[0].Width != name)
                _library.Columns[0].Width = name;
            if (name + _library.Columns[1].Width + _library.Columns[2].Width <= viewport)
                _library.HideHorizontalScroll();
        }

        private Control BuildActions()
        {
            var actions = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty };
            actions.RowStyles.Add(new RowStyle(SizeType.Percent, 34));
            actions.RowStyles.Add(new RowStyle(SizeType.Percent, 33));
            actions.RowStyles.Add(new RowStyle(SizeType.Percent, 33));
            var sessions = BuildActionCard("Игровые сессии", IdleTheme.Mint, _start, _stop);
            sessions.Margin = new Padding(0, 0, 0, 10);
            var achievements = BuildActionCard("Достижения", IdleTheme.Lavender, _unlock, _clear);
            achievements.Margin = new Padding(0, 0, 0, 10);
            var addCard = new IdleCard(3, IdleTheme.Surface) { Padding = new Padding(14, 8, 14, 8) };
            addCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            addCard.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            addCard.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            _appId.AccessibleName = "App ID или ссылка на страницу игры в Steam";
            addCard.Controls.Add(SectionTitle("Добавить игру"), 0, 0);
            var appIdField = TextField(_appId, "App ID или ссылка Steam");
            appIdField.Margin = new Padding(0, 0, 0, 4);
            addCard.Controls.Add(appIdField, 0, 1);
            _add.Dock = DockStyle.Fill;
            _add.Margin = Padding.Empty;
            addCard.Controls.Add(_add, 0, 2);
            actions.Controls.Add(sessions, 0, 0);
            actions.Controls.Add(achievements, 0, 1);
            actions.Controls.Add(addCard, 0, 2);
            return actions;
        }

        private static IdleCard BuildActionCard(string title, Color tone, Button main, Button secondary)
        {
            var card = new IdleCard(3, tone) { Padding = new Padding(14, 8, 14, 8) };
            card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            card.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
            card.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            card.Controls.Add(SectionTitle(title), 0, 0);
            main.Dock = secondary.Dock = DockStyle.Fill;
            main.Margin = new Padding(0, 0, 0, 3);
            secondary.Margin = Padding.Empty;
            card.Controls.Add(main, 0, 1);
            card.Controls.Add(secondary, 0, 2);
            return card;
        }

        private static Control TextField(TextBox field, string placeholder)
        {
            var box = new IdleCard(1, IdleTheme.Surface) { Padding = new Padding(11, 0, 10, 0) };
            box.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            field.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            field.Margin = Padding.Empty;
            field.BackColor = IdleTheme.Surface;
            field.ForeColor = Ink;
            field.Font = IdleTheme.Body;
            field.BorderStyle = BorderStyle.None;
            IdleTheme.SetPlaceholder(field, placeholder);
            box.Controls.Add(field, 0, 0);
            return box;
        }

        private Control BuildStatus()
        {
            var footer = new IdleCard(3, IdleTheme.Surface) { Padding = new Padding(16, 8, 16, 7),
                Margin = new Padding(0, 12, 0, 0) };
            footer.RowStyles.Add(new RowStyle(SizeType.Absolute, 23));
            footer.RowStyles.Add(new RowStyle(SizeType.Absolute, 23));
            footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            _session.Font = IdleTheme.Semibold;
            _savedLabel.Font = IdleTheme.Small;
            _savedLabel.ForeColor = Muted;
            footer.Controls.Add(_session, 0, 0);
            var activity = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            activity.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            activity.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            activity.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _achievementAction.Margin = new Padding(8, 0, 0, 0);
            _achievementAction.LinkColor = Accent;
            _achievementAction.ActiveLinkColor = Ink;
            _achievementAction.Font = IdleTheme.Semibold;
            activity.Controls.Add(_message, 0, 0);
            activity.Controls.Add(_achievementAction, 1, 0);
            footer.Controls.Add(activity, 0, 1);
            footer.Controls.Add(_savedLabel, 0, 2);
            return footer;
        }

        private async Task RefreshAsync()
        {
            if (_loading || _busy || _closing)
                return;
            _loading = true;
            UpdateControls();
            SetMessage("Обновляю список игр Steam…", false);
            try
            {
                _games = await Task.Run(() => SteamLibrary.Load());
                SetMessage(_games.Count == 0 ? "Список игр в кэше пуст. Можно ввести App ID вручную." : "", false);
            }
            catch (Exception error)
            {
                _games.Clear();
                SetMessage(error is FileNotFoundException ? "Кэш библиотеки ещё пуст. Введите App ID вручную." : error.Message, true);
            }
            finally
            {
                _loading = false;
                if (!_closing)
                {
                    FilterLibrary();
                    UpdateControls();
                }
            }
        }

        private void FilterLibrary()
        {
            string filter = _search.Text.Trim();
            uint previousId = _library.SelectedItems.Count == 0 ? 0 : ((SteamGame)_library.SelectedItems[0].Tag).AppId;
            var games = LibraryGames().ToList();
            _checked.IntersectWith(games.Select(game => game.AppId));
            var filtered = games
                .Where(game => game.Name.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
                    game.AppId.ToString(CultureInfo.InvariantCulture).Contains(filter))
                .OrderBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            _updatingList = true;
            _library.BeginUpdate();
            try
            {
                _library.Items.Clear();
                foreach (var game in filtered)
                {
                    var item = new ListViewItem(new[] { game.Name, game.AppId.ToString(CultureInfo.InvariantCulture),
                        _sessions.ContainsKey(game.AppId) ? "В сессии" : "" });
                    item.Tag = game;
                    item.ToolTipText = game.Name;
                    _library.Items.Add(item);
                    item.Checked = _checked.Contains(game.AppId);
                    item.Selected = game.AppId == previousId;
                }
            }
            finally
            {
                _library.EndUpdate();
                _updatingList = false;
            }
            FitLibraryColumns();
            UpdateControls();
        }

        private IEnumerable<SteamGame> LibraryGames()
        {
            var libraryIds = new HashSet<uint>(_games.Select(game => game.AppId));
            return _games.Concat(_manual.Values.Where(game => !libraryIds.Contains(game.AppId)));
        }

        private bool AllGamesChecked()
        {
            return _checked.Count > 0 && _games.All(game => _checked.Contains(game.AppId)) && _manual.Keys.All(_checked.Contains);
        }

        private void ToggleAllGames()
        {
            bool select = !AllGamesChecked();
            _checked.Clear();
            if (select)
                _checked.UnionWith(LibraryGames().Select(game => game.AppId));
            FilterLibrary();
        }

        private void AddGame()
        {
            uint id;
            if (!AppId.TryRead(_appId.Text, out id))
                return;
            if (!_manual.ContainsKey(id) && !_games.Any(game => game.AppId == id))
                _manual[id] = new SteamGame(id, "App ID " + id.ToString(CultureInfo.InvariantCulture));
            _checked.Add(id);
            _appId.Clear();
            _search.Clear();
            FilterLibrary();
            foreach (ListViewItem item in _library.Items)
            {
                if (((SteamGame)item.Tag).AppId == id)
                {
                    item.Selected = item.Focused = true;
                    item.EnsureVisible();
                    break;
                }
            }
            _library.Focus();
        }

        private async Task<bool> StartAsync(uint[] ids, bool automatic, SteamContext reconnectContext = null)
        {
            if (_busy || _loading || ids.Length == 0 || _closing)
                return ids.Length == 0;
            _busy = true;
            UpdateControls();
            SetMessage("Запускаю выбранные игры…", false);
            string failure = null;
            int started = 0;
            try
            {
                var context = reconnectContext ?? SteamContext.Read();
                if (automatic && (_saved == null || _saved.Account != context.Account))
                    throw new InvalidOperationException("Для восстановления войдите в аккаунт Steam, в котором сохранены игры.");
                RemoveExitedSessions();
                if (_sessions.Values.Any(session => session.Account != context.Account))
                    throw new InvalidOperationException("Steam сменил аккаунт. Остановите предыдущие сессии и повторите запуск.");

                foreach (uint id in ids)
                {
                    try
                    {
                        if (_closing || (automatic && !CanRestoreSavedSession()))
                            break;
                        if (!context.IsCurrent())
                            throw new InvalidOperationException("Steam закрылся или сменил аккаунт.");
                        var session = await OpenAsync(context, id);
                        if (_sessionContext != null && _sessionContext.Account != context.Account)
                        {
                            _desiredSessions.Clear();
                            _reconnectPending = false;
                        }
                        _sessionContext = context;
                        _desiredSessions.Add(id);
                        _sessions.Add(id, session);
                        UpdateTrayText();
                        _manual[id] = session.Game;
                        ++started;
                    }
                    catch (Exception error)
                    {
                        failure = error.Message;
                        if (!context.IsCurrent())
                            break;
                    }
                }
                if (!automatic && reconnectContext == null && started > 0)
                {
                    var saved = new SavedSession(context.Account,
                        _sessions.Values.Select(session => session.Game).OrderBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase));
                    Settings.SaveSession(saved);
                    _saved = saved;
                }
            }
            catch (Exception error) { failure = error.Message; }
            finally
            {
                _busy = false;
                if (!_closing)
                    FilterLibrary();
            }
            SetMessage(failure != null ? failure : started > 0 ? "Запущено игр: " + started : "", failure != null);
            if ((automatic || reconnectContext != null) && _sessions.Count > 0 && _games.Count == 0)
                await RefreshAsync();
            return started == ids.Length;
        }

        private async Task<ActiveSession> OpenAsync(SteamContext context, uint id)
        {
            var game = await Task.Run(() => SteamLibrary.CheckAccess(context, id));
            if (_closing)
                throw new OperationCanceledException();
            var start = new ProcessStartInfo(Application.ExecutablePath, String.Format(CultureInfo.InvariantCulture,
                "--session {0} {1}", id, context.Account))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            start.EnvironmentVariables["SteamAppId"] = id.ToString(CultureInfo.InvariantCulture);
            var worker = Process.Start(start);
            _connecting = worker;
            string failure;
            try
            {
                string reply = await ReadReplyAsync(worker, 10);
                if (reply == "OK" && context.IsCurrent())
                {
                    _connecting = null;
                    return new ActiveSession(game, context.Account, worker);
                }
                failure = reply == "OK" ? "Steam закрылся или сменил аккаунт во время подключения." :
                    ReplyError(reply, "Steam не подтвердил подключение к App ID " + id + ".");
            }
            catch (Exception error) { failure = error.Message; }
            try { await Task.Run(() => CloseWorker(worker)); }
            finally { _connecting = null; }
            throw new InvalidOperationException(failure);
        }

        private async Task StopAsync()
        {
            _autoPending = false;
            _autoRetryUntil = DateTime.MinValue;
            _reconnectPending = false;
            _sessionContext = null;
            _desiredSessions.Clear();
            _busy = true;
            UpdateControls();
            try
            {
                await CloseActiveSessionsAsync();
                SetMessage("Сессии остановлены.", false);
            }
            catch (Exception error) { SetMessage(error.Message, true); }
            finally
            {
                _busy = false;
                if (!_closing)
                    FilterLibrary();
            }
        }

        private async Task CloseActiveSessionsAsync()
        {
            var workers = _sessions.Values.Select(session => session.Worker).ToArray();
            _sessions.Clear();
            UpdateTrayText();
            await Task.WhenAll(workers.Select(worker => Task.Run(() => CloseWorker(worker))));
        }

        private void RemoveExitedSessions()
        {
            var stopped = _sessions.Values.Where(session => session.Worker.HasExited).ToArray();
            if (stopped.Length == 0)
                return;
            foreach (var session in stopped)
            {
                _sessions.Remove(session.Game.AppId);
                CloseWorker(session.Worker);
            }
            UpdateTrayText();
            if (!_closing)
            {
                FilterLibrary();
                if (!_reconnectPending)
                    SetMessage("Steam завершил сессию одной или нескольких игр.", false);
            }
        }

        private static void CloseWorker(Process worker)
        {
            using (worker)
            {
                try { worker.StandardInput.Close(); }
                catch (IOException) { }
                if (!worker.WaitForExit(1700))
                {
                    try { worker.Kill(); }
                    catch (InvalidOperationException) { }
                    worker.WaitForExit(1000);
                }
            }
        }

        private async Task ChangeAchievementsAsync(bool unlock)
        {
            if (_busy || _loading)
                return;
            var games = AchievementTargets();
            if (games.Length == 0)
                return;
            SteamContext context;
            try { context = SteamContext.Read(); }
            catch (InvalidOperationException error) { SetMessage(error.Message, true); return; }
            string action = unlock ? "Открыть все доступные достижения" : "Сбросить все доступные достижения";
            string prompt = games.Length == 1 ? action + " в игре «" + games[0].Name + "»?" :
                action + " для всех отмеченных игр (" + games.Length + ")?";
            if (!unlock)
                prompt += "\n\nSteam может удалить исходные даты получения этих достижений.";
            using (var confirmation = CreateNoticeDialog(this, unlock ? "Открыть достижения" : "Сбросить достижения", prompt,
                unlock ? "Открыть" : "Сбросить", unlock ? ButtonTone.Primary : ButtonTone.Blush, true))
                if (confirmation.ShowDialog(this) != DialogResult.Yes || _busy)
                    return;

            await RunAchievementOperationAsync(games, unlock, context);
        }

        private SteamGame[] AchievementTargets()
        {
            if (_checked.Count > 0)
                return LibraryGames().Where(game => _checked.Contains(game.AppId))
                    .OrderBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            var selected = SelectedGame();
            return selected == null ? new SteamGame[0] : new[] { selected };
        }

        private async Task RunAchievementOperationAsync(SteamGame[] games, bool unlock, SteamContext context)
        {
            _busy = _writing = true;
            _stopAchievements = false;
            _achievementResults.Clear();
            UpdateControls();
            int failed = 0;
            string interrupted = null;
            try
            {
                foreach (var game in games)
                {
                    if (_stopAchievements || _closing)
                        break;
                    if (!context.IsCurrent())
                    {
                        interrupted = "Steam закрылся или сменил аккаунт.";
                        break;
                    }

                    SetMessage("Достижения · " + (_achievementResults.Count + 1) + " из " + games.Length + " · " + game.Name, false);
                    string result;
                    try { result = await UpdateGameAchievementsAsync(game, unlock, context); }
                    catch (Exception error) { result = error.Message; ++failed; }
                    _achievementResults.Add(games.Length == 1 ? result : game.Name + " · " + result);
                }
            }
            finally
            {
                _writing = _busy = false;
                if (!_closing)
                    FilterLibrary();
            }

            if (interrupted == null && games.Length == 1 && _achievementResults.Count == 1)
                SetMessage(_achievementResults[0], failed > 0);
            else
            {
                string summary = "Обработано " + _achievementResults.Count + " из " + games.Length + " · Ошибок " + failed;
                SetMessage(interrupted != null ? interrupted + " " + summary : _stopAchievements ? "Остановлено. " + summary : summary,
                    interrupted != null || failed > 0);
            }
        }

        private async Task<string> UpdateGameAchievementsAsync(SteamGame game, bool unlock, SteamContext context)
        {
            string result = null, failure = null;
            bool timedOut = false;
            Process worker = null;
            try
            {
                ActiveSession session;
                if (_sessions.TryGetValue(game.AppId, out session) && session.Account == context.Account && !session.Worker.HasExited)
                    worker = session.Worker;
                else
                {
                    session = await OpenAsync(context, game.AppId);
                    _temporary = worker = session.Worker;
                }

                await worker.StandardInput.WriteLineAsync(unlock ? "UNLOCK" : "CLEAR");
                await worker.StandardInput.FlushAsync();
                string reply = await ReadReplyAsync(worker, 34);
                if (reply == null || !reply.StartsWith("OK ", StringComparison.Ordinal))
                    throw new InvalidOperationException(ReplyError(reply, "Не получен результат. Проверьте достижения в клиенте Steam перед повтором."));
                result = reply.Substring(3);
            }
            catch (TimeoutException)
            {
                failure = "Steam не подтвердил результат вовремя. Проверьте достижения в Steam перед повтором.";
                timedOut = true;
            }
            catch (Exception error) { failure = error.Message; }

            if (worker != null && (_temporary == worker || timedOut))
            {
                if (_temporary != worker)
                {
                    _sessions.Remove(game.AppId);
                    UpdateTrayText();
                }
                try { await Task.Run(() => CloseWorker(worker)); }
                catch (Exception error) { failure = failure ?? error.Message; }
                finally { _temporary = null; }
            }
            if (failure != null)
                throw new InvalidOperationException(failure);
            return result;
        }

        private void RequestAchievementStop()
        {
            _stopAchievements = true;
            _achievementAction.Enabled = false;
            SetMessage("Останавливаю обработку после текущей игры…", false);
        }

        private void ShowAchievementResults()
        {
            using (var dialog = CreateAchievementResultsDialog())
                dialog.ShowDialog(this);
        }

        private Form CreateAchievementResultsDialog()
        {
            var dialog = IdleTheme.Dialog(this, "Результаты достижений", new Size(690, 430), true);
            dialog.MinimumSize = new Size(530, 330);
            var layout = DialogFrame("Результаты достижений", "Обработано игр " + _achievementResults.Count, IdleTheme.Lavender);
            var card = new IdleCard(1, IdleTheme.Surface) { Padding = new Padding(15, 13, 13, 13) };
            var results = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, ReadOnly = true,
                BorderStyle = BorderStyle.None, BackColor = IdleTheme.Surface, ForeColor = Ink, Margin = Padding.Empty,
                Font = IdleTheme.Body, Text = String.Join(Environment.NewLine + Environment.NewLine, _achievementResults) };
            card.Controls.Add(results, 0, 0);
            var close = ButtonFor("Закрыть", ButtonTone.Primary);
            close.DialogResult = DialogResult.OK;
            dialog.AcceptButton = dialog.CancelButton = close;
            layout.Controls.Add(card, 0, 1);
            layout.Controls.Add(DialogButtons(close), 0, 2);
            dialog.Controls.Add(layout);
            dialog.ActiveControl = close;
            return dialog;
        }

        private static Form CreateNoticeDialog(Form owner, string title, string message, string action, ButtonTone tone, bool confirm)
        {
            var dialog = IdleTheme.Dialog(owner, title, new Size(526, 257));
            var layout = DialogFrame(title, "", tone == ButtonTone.Blush ? IdleTheme.Blush : IdleTheme.Lavender);
            var card = new IdleCard(1, IdleTheme.Surface) { Padding = new Padding(15, 10, 15, 10) };
            var copy = IdleTheme.Label(message, IdleTheme.Body, Ink, ContentAlignment.TopLeft);
            copy.Padding = new Padding(0, 2, 0, 0);
            card.Controls.Add(copy, 0, 0);
            var submit = ButtonFor(action, tone);
            submit.DialogResult = confirm ? DialogResult.Yes : DialogResult.OK;
            Button initial = submit;
            if (confirm)
            {
                var cancel = ButtonFor("Отмена");
                cancel.DialogResult = DialogResult.No;
                dialog.AcceptButton = dialog.CancelButton = cancel;
                layout.Controls.Add(DialogButtons(submit, cancel), 0, 2);
                initial = cancel;
            }
            else
            {
                dialog.AcceptButton = dialog.CancelButton = submit;
                layout.Controls.Add(DialogButtons(submit), 0, 2);
            }
            layout.Controls.Add(card, 0, 1);
            dialog.Controls.Add(layout);
            dialog.ActiveControl = initial;
            return dialog;
        }

        private static TableLayoutPanel DialogFrame(string title, string subtitle, Color tone)
        {
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
                Padding = new Padding(19, 15, 19, 13) };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, subtitle.Length == 0 ? 69 : 94));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 49));
            var header = new IdleCard(subtitle.Length == 0 ? 1 : 2, tone) { Padding = new Padding(15, 8, 15, 8),
                Margin = new Padding(0, 0, 0, 9) };
            var heading = IdleTheme.Label(title, IdleTheme.DialogTitle, Ink);
            if (subtitle.Length > 0)
            {
                heading.AutoSize = true;
                heading.Margin = new Padding(0, 0, 0, 5);
                header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                header.Controls.Add(IdleTheme.Label(subtitle, IdleTheme.Body, Muted, ContentAlignment.TopLeft), 0, 1);
            }
            else
                header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            header.Controls.Add(heading, 0, 0);
            layout.Controls.Add(header, 0, 0);
            return layout;
        }

        private static Control DialogButtons(params Button[] buttons)
        {
            var row = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(0, 9, 0, 0),
                WrapContents = false, FlowDirection = FlowDirection.RightToLeft };
            row.Controls.AddRange(buttons);
            return row;
        }

        private static void ShowSettingsError(Form owner, string error)
        {
            using (var dialog = CreateNoticeDialog(owner, "Не удалось сохранить настройку", error, "Закрыть", ButtonTone.Primary, false))
                dialog.ShowDialog(owner);
        }

        private static async Task<string> ReadReplyAsync(Process worker, int timeoutSeconds)
        {
            Task<string> read = worker.StandardOutput.ReadLineAsync();
            if (await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(timeoutSeconds))) != read)
                throw new TimeoutException("Steam не ответил вовремя. Проверьте, что клиент открыт.");
            return await read;
        }

        private static string ReplyError(string reply, string fallback)
        {
            return reply != null && reply.StartsWith("ERR ", StringComparison.Ordinal) ? reply.Substring(4) : fallback;
        }

        private async Task TickAsync()
        {
            if (_closing)
                return;
            if (_showRequest != null && _showRequest.WaitOne(0))
                RestoreFromTray();
            if (_busy)
                return;
            if (_sessionContext != null && _desiredSessions.Count > 0 && !_sessionContext.IsCurrent())
            {
                if (!_reconnectPending)
                {
                    _reconnectPending = true;
                    _nextReconnectCheck = DateTime.UtcNow;
                    _autoPending = false;
                    SetMessage("Steam отключён. Восстановлю игры после входа в тот же аккаунт.", false);
                    UpdateTrayText();
                    UpdateControls();
                }
                if (_sessions.Count > 0)
                {
                    _busy = true;
                    UpdateControls();
                    try { await CloseActiveSessionsAsync(); }
                    catch (Exception error) { SetMessage(error.Message, true); }
                    finally
                    {
                        _busy = false;
                        if (!_closing)
                            FilterLibrary();
                    }
                    if (_closing)
                        return;
                }
            }
            RemoveExitedSessions();
            if (_sessions.Count > 0)
                UpdateControls();
            if (_reconnectPending)
            {
                await TryReconnectAsync();
                return;
            }
            if (!_autoPending || _loading || DateTime.UtcNow < _nextAutoCheck)
                return;
            if (!CanRestoreSavedSession())
            {
                _autoPending = false;
                UpdateControls();
                return;
            }
            _nextAutoCheck = DateTime.UtcNow.AddSeconds(3);
            SteamContext context;
            try { context = SteamContext.Read(); }
            catch (InvalidOperationException)
            {
                if (!_steamLaunchTried && !SteamContext.IsClientRunning())
                {
                    _steamLaunchTried = true;
                    try
                    {
                        string exe = Path.Combine(SteamContext.ReadRoot(), "steam.exe");
                        using (Process.Start(new ProcessStartInfo(exe, "-silent") { UseShellExecute = false })) { }
                    }
                    catch (Exception error) { SetMessage("Откройте клиент Steam. " + error.Message, true); }
                }
                return;
            }

            if (context.Account != _saved.Account)
            {
                _autoRetryUntil = DateTime.MinValue;
                SetMessage("Для восстановления войдите в аккаунт Steam, в котором сохранены игры.", false);
                return;
            }

            if (_autoRetryUntil == DateTime.MinValue)
                _autoRetryUntil = DateTime.UtcNow.AddSeconds(90);
            _autoPending = false;
            uint[] pending = _saved.Games.Select(game => game.AppId).Where(id => !_sessions.ContainsKey(id)).ToArray();
            bool started = await StartAsync(pending, true);
            if (!started && !_closing && DateTime.UtcNow < _autoRetryUntil && CanRestoreSavedSession())
            {
                _nextAutoCheck = DateTime.UtcNow.AddSeconds(5);
                _autoPending = true;
                UpdateControls();
            }
        }

        private async Task TryReconnectAsync()
        {
            var previous = _sessionContext;
            if (_loading || previous == null || DateTime.UtcNow < _nextReconnectCheck)
                return;
            _nextReconnectCheck = DateTime.UtcNow.AddSeconds(3);
            SteamContext current;
            try { current = SteamContext.Read(); }
            catch (InvalidOperationException) { return; }

            if (current.Account != previous.Account)
            {
                SetMessage("Для восстановления сессий войдите в прежний аккаунт Steam.", false);
                return;
            }
            uint[] pending = _desiredSessions.Where(id => !_sessions.ContainsKey(id)).ToArray();
            bool restored = await StartAsync(pending, false, current);
            if (_closing || !_reconnectPending)
                return;
            if (restored && _desiredSessions.All(_sessions.ContainsKey))
            {
                _reconnectPending = false;
                SetMessage("Сессии восстановлены после запуска Steam.", false);
                UpdateControls();
            }
            else
            {
                _nextReconnectCheck = DateTime.UtcNow.AddSeconds(15);
                SetMessage("Steam пока не подтвердил все сессии. Повторю подключение.", false);
            }
        }

        private void ShowSettings()
        {
            using (var dialog = CreateSettingsDialog())
                dialog.ShowDialog(this);
        }

        private Form CreateSettingsDialog()
        {
            var dialog = IdleTheme.Dialog(this, "Настройки Steam Idle", new Size(575, 363));
            var layout = DialogFrame("Настройки", "Запуск и сохранённые игры", IdleTheme.Lavender);
            var sections = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
            sections.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            sections.RowStyles.Add(new RowStyle(SizeType.Percent, 50));

            var startupCard = new IdleCard(2, IdleTheme.Mint) { Padding = new Padding(16, 10, 16, 10),
                Margin = new Padding(0, 0, 0, 8) };
            startupCard.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            startupCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var startup = new CheckBox { Text = "Запускать при входе в Windows", Checked = Settings.StartsWithWindows(),
                Dock = DockStyle.Fill, Font = IdleTheme.Semibold, ForeColor = Ink, BackColor = Color.Transparent };
            var hint = IdleTheme.Label("Steam Idle откроется в трее и восстановит сессии после входа в Steam.",
                IdleTheme.Small, Muted, ContentAlignment.TopLeft);
            startupCard.Controls.Add(startup, 0, 0);
            startupCard.Controls.Add(hint, 0, 1);

            var savedCard = new IdleCard(2, IdleTheme.Surface) { Padding = new Padding(16, 9, 14, 9), ColumnCount = 2 };
            savedCard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            savedCard.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            savedCard.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
            savedCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var saved = IdleTheme.Label(SavedGameNames(), IdleTheme.Small, Muted, ContentAlignment.MiddleLeft);
            var forget = ButtonFor("Забыть набор", ButtonTone.Blush);
            forget.Anchor = AnchorStyles.Right;
            forget.Margin = new Padding(8, 0, 0, 0);
            forget.Enabled = _saved != null && !_busy;
            forget.Click += (sender, e) =>
            {
                try
                {
                    Settings.ForgetSession();
                    _saved = null;
                    _autoPending = false;
                    _autoRetryUntil = DateTime.MinValue;
                    saved.Text = SavedGameNames();
                    forget.Enabled = false;
                    UpdateControls();
                }
                catch (Exception error) { ShowSettingsError(dialog, error.Message); }
            };
            savedCard.Controls.Add(SectionTitle("Сохранённый набор"), 0, 0);
            savedCard.Controls.Add(saved, 0, 1);
            savedCard.Controls.Add(forget, 1, 0);
            savedCard.SetRowSpan(forget, 2);
            sections.Controls.Add(startupCard, 0, 0);
            sections.Controls.Add(savedCard, 0, 1);

            var cancel = ButtonFor("Отмена");
            cancel.DialogResult = DialogResult.Cancel;
            var save = ButtonFor("Сохранить", ButtonTone.Primary);
            save.Click += (sender, e) =>
            {
                try
                {
                    Settings.SetStartup(startup.Checked);
                    if (!startup.Checked && _startedWithWindows)
                    {
                        _autoPending = false;
                        _autoRetryUntil = DateTime.MinValue;
                    }
                    UpdateControls();
                    dialog.DialogResult = DialogResult.OK;
                }
                catch (Exception error) { ShowSettingsError(dialog, error.Message); }
            };
            dialog.AcceptButton = save;
            dialog.CancelButton = cancel;
            layout.Controls.Add(sections, 0, 1);
            layout.Controls.Add(DialogButtons(save, cancel), 0, 2);
            dialog.Controls.Add(layout);
            dialog.ActiveControl = startup;
            return dialog;
        }

        private string SavedGameNames()
        {
            return _saved == null ? "Пока пуст" : String.Join(", ", _saved.Games.Select(game => game.Name));
        }

        private void OnClosing(object sender, FormClosingEventArgs e)
        {
            if (_writing && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                RequestAchievementStop();
                return;
            }
            _closing = true;
            _timer.Stop();
            var workers = _sessions.Values.Select(session => session.Worker)
                .Concat(new[] { _connecting, _temporary }).Where(worker => worker != null);
            foreach (var worker in workers)
            {
                try { worker.StandardInput.Close(); }
                catch (IOException) { }
                catch (InvalidOperationException) { }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Dispose();
                if (_trayIcon != null)
                    _trayIcon.Dispose();
                if (_trayMenu != null)
                    _trayMenu.Dispose();
            }
            base.Dispose(disposing);
            if (disposing)
            {
                if (_appIcon != null) _appIcon.Dispose();
                if (_trayAppIcon != null) _trayAppIcon.Dispose();
            }
        }

        private void UpdateControls()
        {
            if (_closing)
                return;
            uint appId;
            _start.Enabled = !_busy && !_loading && _checked.Any(id => !_sessions.ContainsKey(id));
            _stop.Enabled = !_busy && (_desiredSessions.Count > 0 || _autoPending || _reconnectPending);
            var game = SelectedGame();
            _unlock.Enabled = _clear.Enabled = !_busy && !_loading && (_checked.Count > 0 || game != null);
            _refresh.Enabled = !_busy && !_loading;
            _selectAll.Enabled = !_busy && !_loading && (_games.Count > 0 || _manual.Count > 0);
            _selectAll.Text = AllGamesChecked() ? "Снять все галочки" : "Выбрать всё";
            _gameCount.Text = (String.IsNullOrWhiteSpace(_search.Text) ? "Игр " + _library.Items.Count : "Найдено " + _library.Items.Count) +
                " · Отмечено " + _checked.Count;
            _emptyLibrary.Text = _loading ? "Обновляю библиотеку…" : String.IsNullOrWhiteSpace(_search.Text) ?
                "Здесь появятся ваши игры Steam.\nМожно также добавить игру по App ID." : "По этому запросу ничего не найдено.";
            _emptyLibrary.Visible = _library.Items.Count == 0;
            _achievementAction.Text = _writing ? "Остановить обработку" : "Результаты";
            _achievementAction.Enabled = !_writing || !_stopAchievements;
            _achievementAction.Visible = _writing || _achievementResults.Count > 0;
            _appId.Enabled = _library.Enabled = _search.Enabled = !_busy;
            _add.Enabled = !_busy && AppId.TryRead(_appId.Text, out appId);
            _session.Text = _reconnectPending ? "Ожидаю Steam" : "Сессии не запущены";
            if (_sessions.Count > 0)
            {
                _session.Text = "Активных игр " + _sessions.Count;
                ActiveSession selected;
                if (game != null && _sessions.TryGetValue(game.AppId, out selected))
                {
                    TimeSpan elapsed = selected.Elapsed.Elapsed;
                    _session.Text += String.Format("  ·  {0:D2}:{1:D2}:{2:D2}  ·  {3}",
                        (long)elapsed.TotalHours, elapsed.Minutes, elapsed.Seconds, game.Name);
                }
            }
            _session.ForeColor = _sessions.Count > 0 ? IdleTheme.Green : _reconnectPending ? Accent : Ink;
            _savedLabel.Text = SavedText();
        }

        private SteamGame SelectedGame()
        {
            return _library.SelectedItems.Count == 1 ? (SteamGame)_library.SelectedItems[0].Tag : null;
        }

        private string SavedText()
        {
            return _saved == null ? "Набор для автозапуска пока не сохранён" :
                "Набор для автозапуска  ·  " + String.Join(", ", _saved.Games.Select(game => game.Name));
        }

        private sealed class ActiveSession
        {
            internal readonly SteamGame Game;
            internal readonly uint Account;
            internal readonly Process Worker;
            internal readonly Stopwatch Elapsed = Stopwatch.StartNew();

            internal ActiveSession(SteamGame game, uint account, Process worker)
            {
                Game = game;
                Account = account;
                Worker = worker;
            }
        }

        private void SetMessage(string message, bool error)
        {
            if (_closing)
                return;
            _message.Text = message;
            _message.ForeColor = error ? Alert : Muted;
        }

        private static Label LabelFor(string text)
        {
            return IdleTheme.Label(text, IdleTheme.Body, Ink);
        }

        private static Label SectionTitle(string text)
        {
            return IdleTheme.Label(text, IdleTheme.Section, Ink);
        }

        private static Button ButtonFor(string text, ButtonTone tone = ButtonTone.Neutral)
        {
            return new IdleButton(text, tone);
        }

    }
}
