using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GlassIsland;

/// <summary>Общий вид окон настройки: шаги с кнопками и строка состояния.</summary>
public abstract class SetupDialog : GlassWindow
{
    protected StackPanel Body { get; } = new() { Margin = new Thickness(24, 4, 24, 12) };
    protected TextBlock Status { get; } = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), FontWeight = FontWeights.SemiBold };

    protected SetupDialog(string title, bool topmost = false) : base(topmost)
    {
        Title = title;
        Width = 480 + 2 * ShadowRoom;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontSize = 14;

        var close = new Button { Style = (Style)FindResource("Icon"), Content = "\uE711", FontSize = 11, IsCancel = true, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(close, "Закрыть");
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        var header = new DockPanel { Margin = new Thickness(24, 14, 12, 8) };
        header.Children.Add(close);
        header.Children.Add(new TextBlock { Text = title, FontSize = 20, FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"), VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(header, Dock.Top);
        var page = new DockPanel();
        page.Children.Add(header);
        page.Children.Add(new ScrollViewer { Content = Body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
        Inner = page;
        MaxHeight = SystemParameters.WorkArea.Height;
        AllowDrag();
    }

    protected void AddStep(string text) =>
        Body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10), LineHeight = 21 });

    protected Button AddButton(string text, Action click)
    {
        var button = new Button
        {
            Style = (Style)FindResource("Pill"), Content = text, Margin = new Thickness(0, 0, 0, 12), HorizontalAlignment = HorizontalAlignment.Left,
            Focusable = true, FocusVisualStyle = (Style)FindResource("KeyFocus"),
        };
        button.Click += (_, _) => click();
        Body.Children.Add(button);
        return button;
    }

    protected void AddField(Control field, string name)
    {
        field.Style = (Style)FindResource(field is PasswordBox ? "Secret" : "Input");
        field.Margin = new Thickness(0, 0, 0, 12);
        System.Windows.Automation.AutomationProperties.SetName(field, name);
        Body.Children.Add(field);
    }

    protected void Copy(string text)
    {
        try
        {
            Clipboard.SetText(text);
            Status.Text = "Скопировано.";
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            Status.Text = $"Буфер обмена занят. Скопируйте вручную: {text}";
        }
    }

    public static void Open(string target) => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
}

public sealed class SpotifyDialog : SetupDialog
{
    private readonly CancellationTokenSource _cancel = new();

    public SpotifyDialog(SpotifyClient spotify) : base("Подключение Spotify")
    {
        AddStep("Нужен Spotify Premium: без него Spotify не даёт создавать свои приложения. Настройка занимает пару минут и делается один раз.");
        AddStep("1. Откройте кабинет разработчика и нажмите Create app. Название и описание могут быть любыми, в списке API отметьте Web API.");
        AddButton("Открыть кабинет Spotify", () => Open("https://developer.spotify.com/dashboard"));
        AddStep($"2. В поле Redirect URI вставьте этот адрес:\n{SpotifyClient.RedirectUri}");
        AddButton("Скопировать адрес", () => Copy(SpotifyClient.RedirectUri));
        AddStep("3. Сохраните приложение, скопируйте Client ID и вставьте сюда. Client Secret не нужен, никому его не показывайте.");
        var input = new TextBox { Text = spotify.ClientId, FontFamily = new FontFamily("Consolas") };
        AddField(input, "Client ID");

        Button connect = null!;
        connect = AddButton("Подключить", async () =>
        {
            string id = input.Text.Trim();
            if (id.Length != 32 || !id.All(char.IsAsciiHexDigit))
            {
                Status.Text = "Client ID состоит из 32 символов: цифры и буквы a–f.";
                return;
            }
            connect.IsEnabled = false;
            Status.Text = "Подтвердите доступ в открывшейся вкладке браузера…";
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(_cancel.Token);
                limit.CancelAfter(TimeSpan.FromMinutes(5));
                await spotify.ConnectAsync(id, Open, limit.Token);
                Status.Text = "Готово, Spotify подключён. Это окно можно закрыть.";
                Activate();
            }
            catch (SpotifyException e) { Status.Text = e.Message; }
            catch (OperationCanceledException) { Status.Text = "Время ожидания вышло. Попробуйте ещё раз."; }
            finally { connect.IsEnabled = true; }
        });
        connect.IsDefault = true;
        Body.Children.Add(Status);
        Closed += (_, _) => _cancel.Cancel();
    }
}

public sealed class BrowserDialog : SetupDialog
{
    public BrowserDialog(BrowserBridge bridge) : base("Расширение для браузера")
    {
        AddStep("Расширение показывает виджету вкладки со звуком и видео YouTube. Данные остаются на этом компьютере.");
        AddStep("1. Откройте в браузере страницу расширений. Для Chrome это chrome://extensions, для Edge edge://extensions.");
        AddButton("Скопировать адрес для Chrome", () => Copy("chrome://extensions"));
        AddStep("2. Включите справа вверху «Режим разработчика» и нажмите «Загрузить распакованное расширение».");
        AddStep($"3. Выберите эту папку:\n{BrowserSetup.ExtensionFolder}");
        AddButton("Скопировать путь к папке", () => Copy(BrowserSetup.ExtensionFolder));
        AddStep("Не переносите и не удаляйте папку: браузер загружает расширение прямо из неё.");
        AddStep("Если расширение уже стоит, после обновления виджета нажмите ↻ на его карточке и обновите открытые вкладки YouTube.");
        var connection = new TextBlock { FontWeight = FontWeights.SemiBold };
        Body.Children.Add(connection);
        Body.Children.Add(Status);

        void Update() => connection.Text = bridge.Connected is { Count: > 0 } names ? $"Подключено: {string.Join(", ", names)}" : "Ожидаю подключения расширения…";
        Update();
        bridge.Changed += Update;
        Closed += (_, _) => bridge.Changed -= Update;
    }
}

public sealed class CalendarDialog : SetupDialog
{
    public CalendarDialog(CalendarClient calendar, Action changed) : base("Календарь")
    {
        AddStep("Нужна секретная ссылка на ваш календарь в формате iCal. Виджет только читает события, а ссылку хранит зашифрованной на этом компьютере.");
        AddStep("Google: откройте настройки, слева выберите календарь и внизу скопируйте «Закрытый адрес в формате iCal».");
        AddButton("Открыть настройки Google Календаря", () => Open("https://calendar.google.com/calendar/u/0/r/settings"));
        AddStep("Outlook: Настройки → Общие календари → Публикация календаря, скопируйте ссылку ICS.");
        AddStep("Не пересылайте эту ссылку: по ней календарь может прочитать любой.");
        var input = new PasswordBox();
        AddField(input, "Ссылка iCal");
        Button connect = null!;
        connect = AddButton("Подключить", async () =>
        {
            connect.IsEnabled = false;
            Status.Text = "Читаю календарь…";
            try
            {
                var events = await calendar.ConnectAsync(input.Password.Trim());
                input.Clear();
                changed();
                Status.Text = $"Готово. Событий на ближайшие два дня: {events.Count}.";
            }
            catch (FormatException e) { Status.Text = e.Message; }
            catch (Exception e) when (e is System.Net.Http.HttpRequestException or TaskCanceledException) { Status.Text = "Календарь не открылся. Проверьте ссылку и интернет."; }
            finally { connect.IsEnabled = true; }
        });
        connect.IsDefault = true;
        AddButton("Отключить календарь", () =>
        {
            calendar.Disconnect();
            changed();
            Status.Text = "Календарь отключён, ссылка удалена.";
        });
        Body.Children.Add(Status);
        if (calendar.Address is not null) Status.Text = "Календарь подключён.";
    }
}

public sealed class HotkeyDialog : SetupDialog
{
    public HotkeyDialog(Settings settings, Func<string, bool> apply) : base("Горячая клавиша")
    {
        AddStep("Сочетание открывает и закрывает карточку. Щёлкните в поле и нажмите новое: Ctrl, Alt или Shift вместе с латинской буквой или цифрой.");
        var input = new TextBox { Text = settings.Hotkey, IsReadOnly = true };
        AddField(input, "Сочетание клавиш");
        input.PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
            if (key == System.Windows.Input.Key.Tab) return;
            e.Handled = true;
            int code = System.Windows.Input.KeyInterop.VirtualKeyFromKey(key);
            var modifiers = System.Windows.Input.Keyboard.Modifiers;
            // Одного Shift мало: такое сочетание мешало бы печатать.
            if (code is not (>= '0' and <= '9' or >= 'A' and <= 'Z') || (modifiers & (System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Alt)) == 0) return;
            string text = (modifiers.HasFlag(System.Windows.Input.ModifierKeys.Control) ? "Ctrl+" : "") + (modifiers.HasFlag(System.Windows.Input.ModifierKeys.Alt) ? "Alt+" : "")
                + (modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift) ? "Shift+" : "") + (char)code;
            Save(text, $"Готово: {text}.");
        };
        AddButton("Отключить сочетание", () => Save("", "Сочетание отключено."));
        Body.Children.Add(Status);
        Loaded += (_, _) => input.Focus();

        void Save(string text, string done)
        {
            if (!apply(text))
            {
                apply(settings.Hotkey); // вернуть прежнее
                Status.Text = $"{text} уже занято другой программой. Выберите другое.";
                return;
            }
            settings.Hotkey = input.Text = text;
            settings.Save();
            Status.Text = done;
        }
    }
}

/// <summary>Сообщение с одной кнопкой вместо системного окна.</summary>
public sealed class MessageDialog : SetupDialog
{
    private MessageDialog(string text) : base("Kapla", topmost: true)
    {
        AddStep(text);
        AddButton("Понятно", Close).IsDefault = true;
    }

    public static void Show(string text)
    {
        try { new MessageDialog(text).ShowDialog(); }
        catch (Exception e)
        {
            // Сообщают и о сбоях: если стекло не рисуется, причину всё равно нужно показать.
            Settings.Log(e);
            MessageBox.Show(text, "Kapla");
        }
    }
}
