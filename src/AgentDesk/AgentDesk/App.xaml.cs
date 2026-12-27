using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace AgentDesk
{
    /// <summary>負責只執行一份，以及系統匣圖示。</summary>
    public partial class App : Application
    {
        #region Define Field
        private const int AnyProcess = -1;

        private EventWaitHandle? _showEvent;
        private Forms.NotifyIcon? _trayIcon;
        #endregion

        #region Event Function : UI
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\AgentDesk.Show", out bool isFirst);
            if (!isFirst)
            {
                // 已經有一份在執行：請它把視窗叫出來，並把「可以搶到最前面」的權利讓給它
                AllowSetForegroundWindow(AnyProcess);
                _showEvent.Set();
                Shutdown();
                return;
            }

            MainWindow window = new MainWindow();
            MainWindow = window;
            CreateTrayIcon(window);
            ThreadPool.RegisterWaitForSingleObject(
                _showEvent, (_, _) => Dispatcher.BeginInvoke(window.ShowFromTray), null, Timeout.Infinite, false);
            window.Show();
        }

        private void CreateTrayIcon(MainWindow window)
        {
            Forms.ContextMenuStrip menu = new Forms.ContextMenuStrip();
            menu.Items.Add("開啟", null, (_, _) => window.ShowFromTray());
            Forms.ToolStripItem ark = menu.Items.Add(string.Empty, null, (_, _) => window.ToggleArk());
            Forms.ToolStripMenuItem mute = new Forms.ToolStripMenuItem("靜音", null, (_, _) => window.ToggleMute());
            menu.Items.Add(mute);
            menu.Opening += (_, _) =>
            {
                ark.Text = window.IsArkShown ? "隱藏方舟" : "顯示方舟";
                mute.Checked = window.IsMuted;
            };
            menu.Items.Add("結束", null, (_, _) => window.Close());

            using Stream stream = GetResourceStream(new Uri("pack://application:,,,/AgentDesk.ico")).Stream;
            _trayIcon = new Forms.NotifyIcon
            {
                Icon = new Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize),
                Text = "AgentDesk",
                ContextMenuStrip = menu,
                Visible = true,
            };
            _trayIcon.MouseClick += (_, args) =>
            {
                if (args.Button == Forms.MouseButtons.Left)
                    window.ShowFromTray();
            };
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _trayIcon?.Dispose();       // 不處理的話，圖示會殘留到滑鼠移過去才消失
            base.OnExit(e);
        }
        #endregion

        [DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(int processId);
    }
}
