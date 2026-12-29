using System;
using System.Collections.Generic;
using System.Drawing;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: TargetFramework(".NETFramework,Version=v4.8")]
[assembly: AssemblyTitle("9-nine- 樱空简中 · Steam 版")]
[assembly: AssemblyProduct("9-nine- 樱空简中 · Steam 版")]
[assembly: AssemblyVersion("1.1.0.0")]

namespace SakuraSteam
{
    internal static class Program
    {
        [STAThread]
        public static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var resources = Assembly.GetExecutingAssembly();
            var actions = new PatchActions(episode => resources.GetManifestResourceStream(episode.ResourceName), Steam.IsRunning, SteamOriginals.Load);
            Application.Run(new InstallerWindow(actions));
        }
    }

    internal sealed class InstallerWindow : Form
    {
        const string WindowTitle = "9-nine-  樱空简中 · Steam 版";
        const string ForumUrl = "https://bbs2.kdays.net/thread/90";
        const string UsageText = "从 Steam 启动，在 Config → System → Main Text Language 中选择简体中文，日英繁保留。";
        static readonly Color Background = Color.FromArgb(243, 245, 251);
        static readonly Color TextDark = Color.FromArgb(26, 34, 54);
        static readonly Color TextMuted = Color.FromArgb(84, 96, 119);
        static readonly Color Purple = Color.FromArgb(84, 58, 188);
        static readonly Color Success = Color.FromArgb(28, 114, 81);
        static readonly Color Alert = Color.FromArgb(161, 58, 65);

        sealed class EpisodeRow
        {
            internal Episode Episode;
            internal CheckBox Selected;
            internal Label Path, State;
            internal EpisodeStatus Status;
        }

        readonly PatchActions actions;
        readonly List<EpisodeRow> rows = new List<EpisodeRow>();
        readonly Button install, restore, refresh;
        readonly Label activity;
        readonly ToolTip tooltips = new ToolTip();
        bool busy;

        internal InstallerWindow(PatchActions actions)
        {
            this.actions = actions;
            Text = WindowTitle;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 10F);
            BackColor = Background;
            MinimumSize = new Size(680, 555);
            ClientSize = new Size(770, 560);
            AutoScaleMode = AutoScaleMode.Font;
            MaximizeBox = false;

            var frame = new TableLayoutPanel {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5,
                Padding = new Padding(24, 22, 24, 17),
                BackColor = Background
            };
            frame.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            frame.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            frame.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            frame.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            frame.RowStyles.Add(new RowStyle(SizeType.Absolute, 57));
            Controls.Add(frame);

            var heading = new TableLayoutPanel {
                Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1, RowCount = 3, BackColor = Color.FromArgb(29, 34, 66),
                Padding = new Padding(20, 12, 20, 12), Margin = new Padding(0, 0, 0, 12)
            };
            for (int i = 0; i < heading.RowCount; i++) heading.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var title = MakeLabel(WindowTitle, 19F, Color.White, true);
            title.AutoSize = true;
            heading.Controls.Add(title, 0, 0);

            var creditRow = new TableLayoutPanel {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Left,
                ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 5, 0, 5)
            };
            creditRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            creditRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var credit = MakeLabel("感谢樱空汉化组提供简中译文", 10F, Color.White, false);
            credit.AutoSize = true;
            credit.Margin = new Padding(0, 0, 14, 0);
            creditRow.Controls.Add(credit, 0, 0);

            var forum = new LinkLabel {
                Text = "樱空汉化组论坛 ↗", AutoSize = true, Anchor = AnchorStyles.Left, TabStop = true,
                LinkBehavior = LinkBehavior.AlwaysUnderline, LinkColor = Color.FromArgb(204, 194, 255),
                ActiveLinkColor = Color.White, Margin = new Padding(0),
                AccessibleName = "樱空汉化组论坛", AccessibleDescription = ForumUrl
            };
            tooltips.SetToolTip(forum, ForumUrl);
            forum.LinkClicked += OpenForum;
            creditRow.Controls.Add(forum, 1, 0);
            heading.Controls.Add(creditRow, 0, 1);

            var subtitle = MakeLabel("非官方 · 仅限自用。游戏会逐部启动至标题并自动退出。", 9.5F, Color.FromArgb(218, 222, 248), false);
            subtitle.AutoSize = true;
            heading.Controls.Add(subtitle, 0, 2);
            frame.Controls.Add(heading, 0, 0);

            var titles = new TableLayoutPanel {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = Episode.Known.Length,
                Margin = new Padding(0)
            };
            titles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            frame.Controls.Add(titles, 0, 1);
            foreach (Episode episode in Episode.Known)
            {
                titles.RowStyles.Add(new RowStyle(SizeType.Percent, 100F / Episode.Known.Length));
                titles.Controls.Add(CreateEpisodeRow(episode), 0, rows.Count - 1);
            }

            frame.Controls.Add(MakeLabel(UsageText, 9.5F, TextMuted, false), 0, 2);
            activity = MakeLabel("正在检查 Steam 安装位置…", 9F, TextMuted, false);
            frame.Controls.Add(activity, 0, 3);

            var buttons = new FlowLayoutPanel {
                Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false, Padding = new Padding(0, 6, 0, 0), Margin = new Padding(0)
            };
            install = MakeButton("安装所选", true, 128);
            restore = MakeButton("恢复原版", false, 112);
            refresh = MakeButton("重新检测", false, 105);
            buttons.Controls.Add(install);
            buttons.Controls.Add(restore);
            buttons.Controls.Add(refresh);
            frame.Controls.Add(buttons, 0, 4);

            install.Click += async (sender, args) => await RunSelection(false);
            restore.Click += async (sender, args) => await RunSelection(true);
            refresh.Click += async (sender, args) => await Refresh(false);
            Shown += async (sender, args) => await Refresh(true);
            RefreshButtons();
        }

        void OpenForum(object sender, LinkLabelLinkClickedEventArgs e)
        {
            try
            {
                using (Process.Start(new ProcessStartInfo(ForumUrl) { UseShellExecute = true })) { }
            }
            catch (System.ComponentModel.Win32Exception)
            {
                ShowForumAddress();
            }
            catch (InvalidOperationException)
            {
                ShowForumAddress();
            }
        }

        void ShowForumAddress()
        {
            using (var dialog = new Form {
                Text = "打开论坛失败", StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog, ShowInTaskbar = false,
                MinimizeBox = false, MaximizeBox = false, AutoScaleMode = AutoScaleMode.Font,
                Font = Font, ClientSize = new Size(400, 130)
            })
            {
                var panel = new TableLayoutPanel {
                    Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(14)
                };
                panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                var prompt = MakeLabel("无法打开默认浏览器。可复制下方网址。", 10F, TextDark, false);
                prompt.AutoSize = true;
                panel.Controls.Add(prompt, 0, 0);
                var address = new TextBox {
                    Text = ForumUrl, ReadOnly = true, Dock = DockStyle.Top,
                    AccessibleName = "论坛网址", Margin = new Padding(0, 6, 0, 4)
                };
                panel.Controls.Add(address, 0, 1);
                var close = new Button { Text = "关闭", DialogResult = DialogResult.OK, Anchor = AnchorStyles.Right };
                panel.Controls.Add(close, 0, 2);
                dialog.Controls.Add(panel);
                dialog.AcceptButton = dialog.CancelButton = close;
                dialog.Shown += (sender, args) => { address.Focus(); address.SelectAll(); };
                dialog.ShowDialog(this);
            }
        }

        Control CreateEpisodeRow(Episode episode)
        {
            var row = new EpisodeRow { Episode = episode };
            var card = new TableLayoutPanel {
                ColumnCount = 3, RowCount = 2, Dock = DockStyle.Fill,
                BackColor = Color.White, Margin = new Padding(0, 0, 0, 8), Padding = new Padding(12, 5, 12, 5)
            };
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 34));
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 171));
            card.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
            card.RowStyles.Add(new RowStyle(SizeType.Percent, 45));

            row.Selected = new CheckBox { Dock = DockStyle.Fill, CheckAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(4, 0, 0, 0), AccessibleName = "选择 " + episode.Title, Enabled = false };
            row.Selected.CheckedChanged += (sender, args) => RefreshButtons();
            card.Controls.Add(row.Selected, 0, 0);
            card.SetRowSpan(row.Selected, 2);
            card.Controls.Add(MakeLabel(episode.Title, 11F, TextDark, true), 1, 0);

            row.Path = MakeLabel("正在检测…", 9F, TextMuted, false);
            card.Controls.Add(row.Path, 1, 1);
            card.SetColumnSpan(row.Path, 2);
            row.State = MakeLabel("检测中", 9.5F, TextMuted, true);
            row.State.TextAlign = ContentAlignment.MiddleRight;
            card.Controls.Add(row.State, 2, 0);

            rows.Add(row);
            return card;
        }

        static Label MakeLabel(string text, float size, Color color, bool bold)
        {
            return new Label {
                Text = text, ForeColor = color, Font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
                AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill,
                Margin = new Padding(0)
            };
        }

        static Button MakeButton(string text, bool primary, int width)
        {
            var button = new Button {
                Text = text, Width = width, Height = 39, Cursor = Cursors.Hand, FlatStyle = FlatStyle.Flat,
                BackColor = primary ? Purple : Color.White,
                ForeColor = primary ? Color.White : TextDark, Margin = new Padding(9, 0, 0, 0),
                Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold)
            };
            button.FlatAppearance.BorderSize = primary ? 0 : 1;
            button.FlatAppearance.BorderColor = Color.FromArgb(202, 205, 223);
            return button;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (busy && e.CloseReason == CloseReason.UserClosing)
            {
                activity.Text = "请等当前操作结束后关闭。";
                e.Cancel = true;
            }
            base.OnFormClosing(e);
        }

        void SetBusy(bool value, string message)
        {
            busy = value;
            activity.Text = message;
            UseWaitCursor = value;
            foreach (var row in rows)
                row.Selected.Enabled = !value && row.Status != null && row.Status.IsDetected;
            RefreshButtons();
        }

        void RefreshButtons()
        {
            if (install == null || restore == null || refresh == null) return;
            install.Enabled = !busy && rows.Any(row => row.Selected.Checked && row.Status != null
                && (row.Status.State == InstallState.Available || row.Status.State == InstallState.Installed));
            restore.Enabled = !busy && rows.Any(row => row.Selected.Checked && row.Status != null && row.Status.HasPatch);
            refresh.Enabled = !busy;
        }

        EpisodeStatus Inspect(Episode episode)
        {
            try { return actions.Inspect(episode, Steam.Locate(episode)); }
            catch (Exception error) { return new EpisodeStatus { State = InstallState.Blocked, Message = error.Message }; }
        }

        async Task Refresh(bool initial)
        {
            SetBusy(true, "正在检查 Steam 安装位置…");
            EpisodeStatus[] statuses = await Task.Run(() => Episode.Known.Select(Inspect).ToArray());
            for (int i = 0; i < rows.Count; i++) DisplayStatus(rows[i], statuses[i], initial);
            SetBusy(false, "请先退出游戏。安装过程中可能需要等待 Steam 云同步。");
        }

        void DisplayStatus(EpisodeRow row, EpisodeStatus status, bool initial)
        {
            row.Status = status;
            row.Path.Text = status.Path ?? "Steam 未登记安装路径";
            row.State.Text = status.Message.Split('\n')[0];
            row.State.ForeColor = status.HasPatch ? Success : status.State == InstallState.Blocked ? Alert : TextMuted;
            tooltips.SetToolTip(row.Path, status.Path ?? status.Message);
            tooltips.SetToolTip(row.State, status.Message);
            if (initial || !status.IsDetected) row.Selected.Checked = status.IsDetected;
        }

        async Task RunSelection(bool original)
        {
            var selection = rows.Where(row => row.Selected.Checked && row.Status != null && row.Status.IsDetected)
                .Select(row => new KeyValuePair<Episode, string>(row.Episode, row.Status.Path)).ToArray();
            if (selection.Length == 0) return;
            SetBusy(true, original ? "正在逐部核验并恢复原版…" : "等待游戏导出原文件并自动退出。若 Steam 正在确认或云同步，请稍候…");

            string summary = await Task.Run(delegate {
                var result = new List<string>();
                foreach (var game in selection)
                {
                    try
                    {
                        string message = original ? actions.Restore(game.Key, game.Value) : actions.Install(game.Key, game.Value);
                        result.Add(game.Key.Title + "   " + message);
                    }
                    catch (Exception error)
                    {
                        result.Add(game.Key.Title + "   未完成\n" + error.Message);
                    }
                }
                return String.Join("\n\n", result);
            });

            await Refresh(false);
            MessageBox.Show(this, summary, original ? "恢复结果" : "安装结果", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
