// Окна установщика и удаления. Синтаксис C# 5.
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace GlassIsland.Installer
{
    internal sealed class SetupWindow : GlassWindow
    {
        private readonly RadioButton _install, _portable;
        private readonly TextBox _folder = new TextBox();
        private readonly Button _browse, _go;
        private readonly CheckBox _autostart, _run;
        private readonly ProgressBar _progress = new ProgressBar { Maximum = 100 };
        private readonly TextBlock _status = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        private readonly StackPanel _choices = new StackPanel();
        private string _installed;
        private bool _busy;

        public SetupWindow() : base(Program.Title, 520)
        {
            AddText("Права администратора и интернет не нужны.", true, 18);
            Body.Children.Add(_choices);

            _install = Choice("Установить", "Со значком на рабочем столе и в «Пуске»");
            _portable = Choice("Только распаковать", "Для флешки, без записей в системе");
            _install.IsChecked = true;
            _install.Margin = new Thickness(0, 0, 5, 0);
            _portable.Margin = new Thickness(5, 0, 0, 0);
            var ways = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 18) };
            ways.Children.Add(_install);
            ways.Children.Add(_portable);
            _choices.Children.Add(ways);

            _choices.Children.Add(new TextBlock { Text = "ПАПКА", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = (Brush)Resources["Muted"], Margin = new Thickness(2, 0, 0, 6) });
            _browse = CreateButton("Обзор…", false, Browse);
            DockPanel.SetDock(_browse, Dock.Right);
            var place = new DockPanel { Margin = new Thickness(0, 0, 0, 18) };
            place.Children.Add(_browse);
            place.Children.Add(_folder);
            _choices.Children.Add(place);
            _folder.Text = Setup.DefaultFolder;
            System.Windows.Automation.AutomationProperties.SetName(_folder, "Папка");

            _autostart = Check("Запускать вместе с Windows");
            _run = Check("Запустить виджет после установки");

            _go = CreateButton("Установить", true, Go);
            _go.VerticalAlignment = VerticalAlignment.Bottom;
            DockPanel.SetDock(_go, Dock.Right);
            _progress.Visibility = Visibility.Hidden;
            _progress.Margin = new Thickness(0, 6, 0, 0);
            var state = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            state.Children.Add(_status);
            state.Children.Add(_progress);
            var bottom = new DockPanel { Margin = new Thickness(0, 12, 0, 0), MinHeight = 40 };
            bottom.Children.Add(_go);
            bottom.Children.Add(state);
            Body.Children.Add(bottom);

            _portable.Checked += delegate { ShowWay(); };
            _install.Checked += delegate { ShowWay(); };
            Closing += (s, e) => e.Cancel = _busy; // прерванная распаковка оставила бы половину файлов
        }

        private RadioButton Choice(string title, string hint)
        {
            var words = new StackPanel();
            words.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold });
            words.Children.Add(new TextBlock { Text = hint, FontSize = 12, Foreground = (Brush)Resources["Muted"], TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            var choice = new RadioButton { Content = words, GroupName = "way" };
            System.Windows.Automation.AutomationProperties.SetName(choice, title + ". " + hint);
            return choice;
        }

        private CheckBox Check(string text)
        {
            var box = new CheckBox { Content = text, IsChecked = true };
            _choices.Children.Add(box);
            return box;
        }

        private void ShowWay()
        {
            bool portable = _portable.IsChecked == true;
            _autostart.IsEnabled = !portable;
            _go.Content = portable ? "Распаковать" : "Установить";
        }

        private void Browse()
        {
            using (var dialog = new Forms.FolderBrowserDialog { Description = "Куда поместить виджет" })
                if (dialog.ShowDialog() == Forms.DialogResult.OK) _folder.Text = dialog.SelectedPath;
            Activate();
        }

        private void Go()
        {
            if (_installed != null)
            {
                Close();
                return;
            }
            var options = new Options
            {
                Folder = _folder.Text,
                Portable = _portable.IsChecked == true,
                Autostart = _autostart.IsChecked == true,
            };
            SetBusy(true);
            _status.Text = options.Portable ? "Распаковываю…" : "Устанавливаю…";
            var worker = new Thread(() =>
            {
                string exe = null;
                Exception error = null;
                try { exe = Setup.Install(options, p => Dispatcher.BeginInvoke(new Action(() => _progress.Value = p))); }
                catch (Exception e) { error = e; }
                Dispatcher.BeginInvoke(new Action(() => Finish(exe, error)));
            });
            worker.SetApartmentState(ApartmentState.STA); // ярлыки создаёт COM
            worker.Start();
        }

        private void Finish(string exe, Exception error)
        {
            SetBusy(false);
            if (error != null)
            {
                _status.Text = error.Message;
                return;
            }
            _installed = exe;
            _choices.Visibility = Visibility.Collapsed;
            _go.Content = "Готово";
            _status.Text = (_install.IsChecked == true ? "Значок Kapla на рабочем столе. " : "") + "Виджет находится здесь:\n" + Path.GetDirectoryName(exe);
            if (_run.IsChecked != true) return;
            try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) }).Dispose(); }
            catch (System.ComponentModel.Win32Exception e) { _status.Text += "\n\nЗапустить его не удалось: " + e.Message; }
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _progress.Value = 0;
            _progress.Visibility = busy ? Visibility.Visible : Visibility.Hidden;
            _choices.IsEnabled = _go.IsEnabled = !busy;
        }
    }

    internal sealed class UninstallWindow : GlassWindow
    {
        public bool Confirmed { get; private set; }
        public bool Purge { get; private set; }

        public UninstallWindow(string folder) : base("Удалить виджет?", 440)
        {
            AddText("«" + Program.Title + "» будет удалён из папки:\n" + folder, false, 18);
            var purge = new CheckBox { Content = new TextBlock { Text = "Удалить и личные данные: заметки, настройки, входы в Spotify и календарь", TextWrapping = TextWrapping.Wrap } };
            Body.Children.Add(purge);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            row.Children.Add(CreateButton("Отмена", false, Close));
            row.Children.Add(CreateButton("Удалить", true, () =>
            {
                Confirmed = true;
                Purge = purge.IsChecked == true;
                Close();
            }));
            Body.Children.Add(row);
        }
    }

    /// <summary>Сообщение с одной кнопкой вместо системного окна.</summary>
    internal sealed class MessageWindow : GlassWindow
    {
        private MessageWindow(string text) : base(Program.Title, 440)
        {
            AddText(text, false, 18);
            var button = CreateButton("Понятно", true, Close);
            button.HorizontalAlignment = HorizontalAlignment.Right;
            Body.Children.Add(button);
        }

        public static void Show(string text)
        {
            try { new MessageWindow(text).ShowDialog(); }
            catch (Exception) { Forms.MessageBox.Show(text, Program.Title); } // стекло не рисуется, но причину показать нужно
        }
    }
}
