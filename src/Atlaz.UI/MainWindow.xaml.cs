using System.ComponentModel;
using System.Drawing;
using System.Windows;
using Forms = System.Windows.Forms;

namespace Atlaz.UI;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    private Forms.NotifyIcon? _notifyIcon;
    private bool _isRealExit = false;

    public MainWindow()
    {
        InitializeComponent();
        InitializeSystemTray();
        Closing += MainWindow_Closing;
    }

    private void InitializeSystemTray()
    {
        _notifyIcon = new Forms.NotifyIcon
        {
            Text = "Darbot - Darsono Robot (Berjalan di Belakang Layar)",
            Icon = SystemIcons.Application,
            Visible = true
        };

        _notifyIcon.DoubleClick += (_, _) => RestoreFromTray();

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Buka Darbot", null, (_, _) => RestoreFromTray());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Keluar (Exit Darbot)", null, (_, _) =>
        {
            _isRealExit = true;
            Close();
        });

        _notifyIcon.ContextMenuStrip = menu;
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!_isRealExit)
        {
            e.Cancel = true;
            Hide();
            _notifyIcon?.ShowBalloonTip(
                3000,
                "Darbot Tetap Berjalan",
                "Aplikasi disembunyikan ke System Tray agar jadwal otomatis & Bot Telegram tetap aktif.",
                Forms.ToolTipIcon.Info);
            return;
        }

        if (DataContext is ViewModels.MainViewModel vm)
        {
            vm.NotifyAppClosing();
        }

        if (_notifyIcon != null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _notifyIcon = null;
        }
    }
}
