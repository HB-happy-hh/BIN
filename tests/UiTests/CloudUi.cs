using QuickTranslate;
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

internal static partial class Program
{
    private sealed class SampleApi : HttpMessageHandler
    {
        public int Visits;
        public int Translations;
        public bool Block;
        public bool ProOnly;
        public Stream? NextResponse;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Visits++;
            await Task.Delay(25, token).ConfigureAwait(false);
            if (request.Headers.Authorization?.Parameter is not ("sample-key-01" or "sample-key-02"))
                return new(HttpStatusCode.Unauthorized);
            if (request.Method == HttpMethod.Get)
                return new(HttpStatusCode.OK) {Content = new StringContent(ProOnly
                    ? """{"data":[{"id":"deepseek-v4-pro"}]}"""
                    : """{"data":[{"id":"deepseek-flash"},{"id":"deepseek-v4-pro"}]}""")};
            if (Block) await Task.Delay(10000, token).ConfigureAwait(false);
            Translations++;
            if (NextResponse is { } stream)
            {
                NextResponse = null;
                return new(HttpStatusCode.OK) { Content = new StreamContent(stream) };
            }
            var first = Translations == 1 ? "编辑正在" : "编辑目前正在";
            return new(HttpStatusCode.OK) {Content = new StringContent(
                "data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"private\"}}]}\n\n"+
                "data: {\"choices\":[{\"delta\":{\"content\":\""+first+"\"}}]}\n\n"+
                "data: {\"choices\":[{\"delta\":{\"content\":\"邀请审稿人。\"},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n")};
        }
    }

    // Dispatch the click on a real WPF synchronization context, without desktop input or live HTTP.
    static void Until(Action action, Func<bool> done)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        long start = Environment.TickCount64;
        bool started = false;
        Dispatcher.CurrentDispatcher.BeginInvoke(new Action(() => { action(); started = true; }));
        timer.Tick += (_, _) =>
        {
            if ((started && done()) || Environment.TickCount64-start > 6000)
            { timer.Stop(); frame.Continue = false; }
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
        Check(started && done(), "timed out waiting for UI");
    }

    static bool NoLocalLabel(string text) => !text.Contains("混元") && !text.Contains("本地");

    static void CheckSettingsMenus()
    {
        var key = new ApiKeyStore(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid()+".test-key"));
        key.Save("sample-key-01");
        var client = new SampleApi();
        var saved = new TranslationPreferences(ModelNames.Pro, ThinkingLevel.Max);
        using var engines = new TranslationEngines(key, new DeepSeekClient(client), saved.Model);
        var window = new DeepSeekSettings(engines, null, saved) { Opacity=0, ShowActivated=false, ShowInTaskbar=false };
        var hidden = new Style(typeof(ContextMenu), (Style)window.FindResource("ChoiceMenu"));
        hidden.Setters.Add(new Setter(UIElement.OpacityProperty, 0d));
        window.Resources["ChoiceMenu"] = hidden;
        void Flush() => window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        try
        {
            window.Show();
            Flush();
            var row = window.ModelOption;
            var content = (FrameworkElement)row.Content;
            var origin = content.TranslatePoint(new Point(), row);
            var size = content.RenderSize;
            void CheckModelFocus()
            {
                Keyboard.Focus(row);
                Flush();
                var surface = (Border)System.Windows.Media.VisualTreeHelper.GetChild(row, 0);
                Check(row.IsKeyboardFocused && surface.BorderThickness == new Thickness(1) && surface.BorderBrush != null,
                    "the focused model picker must keep its thin border");
                Check(content.TranslatePoint(new Point(), row) == origin && content.RenderSize == size,
                    "model picker moved when focus returned after closing the menu");
            }
            Click(row);
            Flush();
            Check(!window.CanReload(saved, false), "first click must open the settings menu");
            Click(row);
            Flush();
            Check(window.CanReload(saved, false), "second click must close the settings menu");
            CheckModelFocus();

            // Exercise the real captured ContextMenu's class handler as well as
            // the subsequent routed press on its owner, without moving the mouse.
            Click(row);
            Flush();
            var captured = Mouse.Captured as ContextMenu;
            Check(captured is { IsOpen: true } && captured.PlacementTarget == row, "wrong menu captured the press");
            int stamp = Environment.TickCount;
            captured!.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, stamp, MouseButton.Left)
                { RoutedEvent = Mouse.PreviewMouseDownOutsideCapturedElementEvent });
            var down = new MouseButtonEventArgs(Mouse.PrimaryDevice, stamp, MouseButton.Left)
                { RoutedEvent = Mouse.PreviewMouseDownEvent };
            row.RaiseEvent(down);
            Flush();
            Check(!captured.IsOpen && down.Handled && window.CanReload(saved, false),
                "pressing the owner of an open menu should dismiss it without another click");
            CheckModelFocus();

            Click(window.ThinkingOption);
            Flush();
            var thinking = Mouse.Captured as ContextMenu;
            Check(thinking is { IsOpen: true } && thinking.PlacementTarget == window.ThinkingOption &&
                !window.CanReload(saved, false), "open thinking menu must block reload");
            var high = thinking!.Items.OfType<MenuItem>().Single(item=>Equals(item.Tag,ThinkingLevel.High));
            thinking.IsOpen = false;
            high.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Flush();
            Check(window.ThinkingText.Text=="深度" && window.Draft.Thinking == ThinkingLevel.High &&
                !window.CanReload(saved, false), "choosing an effort must update the draft");
            var maximum = window.CreateThinkingMenu().Items.OfType<MenuItem>().Single(item=>Equals(item.Tag,ThinkingLevel.Max));
            maximum.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Flush();
            Check(window.CanReload(saved,false) && window.Draft == saved && client.Visits == 0,
                "restoring the original effort must not issue a request");
            Click(window.ChangeKey);
            Keyboard.Focus(window.KeyEntry);
            Flush();
            Check(window.KeyEntry.IsKeyboardFocused && window.Verify.IsDefaulted && !window.SaveSettings.IsDefaulted,
                "Enter in the password field must invoke the inline confirmation");
            Click(window.CancelChange);
            Check(window.CanReload(saved,false) && window.SaveSettings.IsDefault && client.Visits==0,
                "cancelling the editor must restore normal keyboard submission");
        }
        finally { window.Close(); key.Clear(); }
    }

    private sealed class SettingsCodex : ICodexClient
    {
        public int Connections;
        public bool Fail;
        public Task<CodexModel[]> ConnectAsync(CancellationToken token, bool interactive)
        {
            Connections++;
            if (Fail) throw new InvalidOperationException("无法连接测试账号。");
            return Task.FromResult<CodexModel[]>([
                new("codex:gpt-demo", "GPT Demo", [ThinkingLevel.Low, ThinkingLevel.Medium], ThinkingLevel.Medium, true),
                new("codex:gpt-simple", "GPT Simple", [ThinkingLevel.Low], ThinkingLevel.Low, false)]);
        }
        public Task TranslateAsync(string model, ThinkingLevel level, string instructions, string source,
            Action<string> delta, CancellationToken token) => throw new Exception("Settings must never translate.");
        public void Dispose() { }
    }

    private static void CheckCodexSettings()
    {
        static void Choose(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        static void Pick(DeepSeekSettings settings, string key) =>
            Choose(settings.CreateEngineMenu().Items.OfType<MenuItem>().Single(x => Equals(x.Tag, key)));

        var prompt = new CodexConnectionDialog();
        Save(prompt,446,294,"codex-confirm.png");
        Check(prompt.Notice.Visibility == Visibility.Collapsed, "quota confirmation shown prematurely");
        Click(prompt.Connect);
        Save(prompt,446,294,"codex-quota.png");
        Check(prompt.Notice.Visibility == Visibility.Visible && !prompt.Front.IsEnabled &&
            prompt.Usage.Text.Contains("消耗 Codex 额度") && prompt.DialogResult != true,
            "first click must only show the usage confirmation");
        Click(prompt.Back);
        Check(prompt.Notice.Visibility == Visibility.Collapsed && prompt.Front.IsEnabled && prompt.DialogResult != true,
            "cancel must return to the first confirmation");
        prompt.Close();

        var fake = new SettingsCodex();
        var key = new ApiKeyStore(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid()+".test-key"));
        using var service = new TranslationEngines(key, new DeepSeekClient(new SampleApi()), codex: fake);
        var first = new DeepSeekSettings(service, null);
        Pick(first, "codex"); // No owner HWND, so no way to approve the dialog.
        Check(fake.Connections == 0 && !first.Draft.CodexApproved && !first.SaveSettings.IsEnabled,
            "no implicit Codex connection when the dialog cannot be confirmed");
        service.ConnectCodexAsync(CancellationToken.None).GetAwaiter().GetResult();
        Pick(first, "codex");
        Save(first,372,(int)first.Height,"settings-codex.png");
        Check(first.Draft.IsCodex && first.Draft.CodexApproved && first.EngineText.Text == "Codex" &&
            first.KeySection.Visibility == Visibility.Collapsed && first.ModelText.Text=="GPT Demo" &&
            first.ThinkingText.Text=="中" && first.SaveSettings.IsEnabled && !service.Configured &&
            first.CreateThinkingMenu().Items.Count==2, "Codex setup must work without a DeepSeek key");
        first.ContextOption.IsChecked = true;
        Choose((MenuItem)first.CreateThinkingMenu().Items[0]);
        var stale = (MenuItem)first.CreateThinkingMenu().Items[1];
        Choose((MenuItem)first.CreateModelMenu().Items[1]);
        Choose(stale);
        Check(first.ModelText.Text=="GPT Simple" && first.ThinkingText.Text=="低" &&
            first.CreateThinkingMenu().Items.Count==1, "a stale menu cannot apply a different model's effort");
        Pick(first, "deepseek");
        Check(first.KeySection.Visibility==Visibility.Visible && !first.SaveSettings.IsEnabled &&
            !first.ThinkingOption.IsEnabled && first.ContextOption.IsChecked==false, "do not mix provider settings");
        Pick(first, "codex");
        Check(first.ModelText.Text=="GPT Simple" && first.ContextOption.IsChecked==true &&
            fake.Connections==1, "switching back to Codex must restore the saved choices");
        Click(first.SaveSettings);
        Check(first.Confirmed && first.Draft.IsCodex && first.Draft.CloudContext, "Codex choice not saved");

        // An already approved engine can reconnect without asking again.
        using var next = new TranslationEngines(key, new DeepSeekClient(new SampleApi()), codex: fake);
        var approved = first.Draft.SelectModel(ModelNames.Flash);
        var again = new DeepSeekSettings(next, null, approved);
        fake.Fail = true;
        Pick(again, "codex");
        Check(fake.Connections == 2 && again.Draft.Model==ModelNames.Flash &&
            again.Feedback.Text.Contains("无法连接") && !again.Confirmed, "failed connection must keep the draft");
        fake.Fail = false;
        Pick(again, "codex");
        Check(fake.Connections == 3 && again.Draft.Model=="codex:gpt-simple" && again.Draft.CloudContext,
            "approved reconnect must use the previous model and context setting");
        again.Close();
        key.Save("sample-key-01");
        using var existing = new TranslationEngines(key, new DeepSeekClient(new SampleApi()), codex: fake);
        var back = new DeepSeekSettings(existing, null, first.Draft);
        Until(() => Pick(back,"deepseek"), () => back.SaveSettings.IsEnabled);
        Check(back.EngineText.Text=="DeepSeek" && back.Draft.Model==ModelNames.Flash &&
            back.ContextOption.IsChecked==false && back.Feedback.Text.Length==0,
            "first switch to an already configured key must load models without leaking Codex context");
        Pick(back, "codex");
        Check(back.Draft.IsCodex && back.Draft.CloudContext && back.KeySection.Visibility==Visibility.Collapsed &&
            back.Feedback.Text.Length==0, "restoring Codex must not show DeepSeek feedback");
        back.Close();
        key.Clear();
    }

    static void CheckCloudControls()
    {
        CheckCodexSettings();
        var client = new SampleApi();
        var keyPath = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid()+".test-key");
        var keys = new ApiKeyStore(keyPath);
        using var services = new TranslationEngines(keys, new DeepSeekClient(client));
        var home = new Home(services);
        var config = new TranslationPreferences();
        string? setup = "";
        home.SettingsRequested += id => setup = id;
        home.ApplyPreferences(config);
        var settings = new DeepSeekSettings(services,null);
        var levels = new[] { ThinkingLevel.Off, ThinkingLevel.Low, ThinkingLevel.High, ThinkingLevel.Max };
        string[] labels = ["关闭", "轻度", "深度", "最高"];
        void CheckLevel(ThinkingLevel level, bool enabled)
        {
            var choices = settings.CreateThinkingMenu().Items.OfType<MenuItem>().ToArray();
            Check(settings.ThinkingOption.IsEnabled==enabled && settings.Draft.Thinking==level &&
                (enabled ? choices.Select(item=>item.Tag).SequenceEqual(levels.Cast<object>()) &&
                    choices.Select(item=>item.Header).SequenceEqual(labels) &&
                    choices.Single(item=>item.IsChecked).Tag is ThinkingLevel selected && selected==level &&
                    settings.ThinkingText.Text == ModelNames.LevelLabel(level) :
                    choices.Length==0 && settings.ThinkingText.Text=="—"),
                $"the effort menu must match the model and the draft (enabled={enabled})");
        }
        static void Choose(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        static MenuItem[] ModelChoices(DeepSeekSettings dialog) => dialog.CreateModelMenu().Items
            .OfType<MenuItem>().Where(item => !Equals(item.Header, "刷新模型")).ToArray();
        void ApplyDraft()
        {
            config = settings.Draft with { CloudContext = settings.ContextOption.IsChecked == true };
            home.ApplyPreferences(config);
        }
        void Select(int index)
        {
            Choose(ModelChoices(settings)[index]);
            var choices = ModelChoices(settings);
            Check(choices.Count(item => item.IsChecked)==1 && choices[index].IsChecked &&
                Equals(choices[index].Tag, settings.Draft.Model) &&
                settings.ModelText.Text==ModelNames.Full(settings.Draft.Model), "model dropdown lost selection");
            ApplyDraft();
        }
        Check(home.FindName("SmartTab")==null && home.FindName("ComputingTab")==null && home.FindName("GeneralTab")==null,
            "manual tabs remain");
        Check(Equals(home.TranslateButton.Content, "翻译"), "initial action");
        Check(!config.IsCloud && !settings.ThinkingOption.IsEnabled && !settings.ContextOption.IsEnabled &&
            settings.ContextOption.IsChecked == false && settings.CreateModelMenu().Items.Count == 0 &&
            !settings.ModelOption.IsEnabled && settings.ModelText.Text=="未选择",
            "fresh install must require explicit cloud setup");
        CheckLevel(ThinkingLevel.Off, false);
        Check(home.FindName("ModelButton")==null &&
            home.SettingsButton.Background is System.Windows.Media.SolidColorBrush b && b.Color.A == 0,
            "caption gear should be transparent");
        Click(home.SettingsButton);
        Check(setup == null && client.Visits == 0, "setup option did not request settings");
        setup = "";
        home.Entry.Text="monitor";
        Click(home.TranslateButton);
        Check(setup == null && client.Visits == 0 && home.Result.Text == "" && !home.HasResult,
            "unconfigured submit must not fall back to a dictionary or send text");
        Save(home,534,550,"home-unconfigured.png");
        home.UpdateState(true);
        Check(!home.TranslateButton.IsEnabled && home.Result.Text=="" && home.Entry.Text=="","paused");
        home.UpdateState(false);
        home.Entry.Text="中文"; Click(home.TranslateButton);
        Check(home.Result.Text=="" && !home.HasResult && home.Message.Text.Contains("英文"),"non-English");
        var popup = new Overlay();
        popup.Card.Visibility=Visibility.Visible;
        popup.Chip.Visibility=Visibility.Collapsed;
        string? asked = "";
        popup.SettingsRequested += id=>asked=id;
        SavePicker(popup.ModelPopup,"cloud-unconfigured.png");
        Check(popup.ModelOptions.Children.Count == 0 && !popup.ThinkingButton.IsEnabled &&
            NoLocalLabel(popup.ModelLabel.Text + popup.ModelNotice.Text + AutomationProperties.GetName(popup.ModelButton)),
            "empty overlay must not offer bundled or unverified models");
        Click(popup.SettingsButton);
        Check(asked==null && !popup.ModelPopup.IsOpen && client.Visits==0, "clicked before configured");
        int credentialChanges=0;
        settings.CredentialChanged+=()=>credentialChanges++;
        Save(settings,372,(int)settings.Height,"settings-first.png");
        var engines = settings.CreateEngineMenu();
        RenderPreview(engines,(int)engines.Width,0,"settings-engines.png",System.Windows.Media.Brushes.White);
        Check(settings.EngineText.Text=="请选择翻译引擎" && settings.KeySection.Visibility==Visibility.Collapsed &&
            !settings.SaveSettings.IsEnabled && !settings.ContextOption.IsEnabled &&
            engines.Items.OfType<MenuItem>().Select(item=>item.Tag).SequenceEqual(new object[]{"codex","deepseek"}) &&
            settings.CanReload(config,false), "a fresh install must not silently select an engine");
        Choose((MenuItem)engines.Items[1]);
        Save(settings,372,(int)settings.Height,"cloud-settings.png");
        Check(settings.KeyState.Text=="未配置" && settings.KeyState.Visibility==Visibility.Collapsed &&
            settings.KeyField.Visibility==Visibility.Visible &&
            settings.GetKey.Visibility==Visibility.Visible && settings.ChangeKey.Visibility==Visibility.Collapsed &&
            settings.CancelChange.Visibility==Visibility.Collapsed && settings.KeySection.Visibility==Visibility.Visible &&
            settings.Verify.Visibility==Visibility.Visible && Equals(settings.Verify.Content,"验证") &&
            settings.Verify.IsDefault && !settings.SaveSettings.IsDefault && !settings.SaveSettings.IsEnabled &&
            !settings.CanReload(config,false),
            "DeepSeek selection should expose key verification and help, blocking reload while editing");
        double verifyX = settings.Verify.TranslatePoint(new Point(),(UIElement)settings.Content).X;
        settings.SelectionOption.IsChecked=false;
        Check(settings.SaveSettings.IsEnabled,"users can still pause selection before setting up a key");
        settings.SelectionOption.IsChecked=true;
        Click(settings.Verify);
        Check(settings.Feedback.Text.Contains("粘贴") && client.Visits==0 && !settings.Confirmed,
            "empty key verification must not submit the settings or contact the API");
        settings.KeyEntry.Password="bad";
        Check(!settings.SaveSettings.IsEnabled && settings.Feedback.Visibility==Visibility.Collapsed,
            "typing should clear the prior warning and prevent saving unverified input");
        Until(() =>
        {
            Click(settings.Verify);
            Check(!settings.Verify.IsEnabled && !settings.KeyEntry.IsEnabled && !settings.SaveSettings.IsEnabled,
                "verification must lock out concurrent submissions");
            Click(settings.Verify);
        },()=>settings.Verify.IsEnabled);
        Save(settings,372,(int)settings.Height,"settings-first-error.png");
        Check(Math.Abs(settings.Verify.TranslatePoint(new Point(),(UIElement)settings.Content).X-verifyX)<=1 &&
            settings.Feedback.ActualHeight<24, "an invalid key should not shift the first-use form");
        Check(!services.Configured && settings.KeyState.Text=="未配置" &&
            settings.Feedback.Text.Contains("无效") && keys.Read()==null && client.Visits==1 &&
            settings.GetKey.Visibility==Visibility.Visible &&
            settings.Feedback.Visibility==Visibility.Visible &&
            settings.KeyField.ReadLocalValue(Border.BorderBrushProperty) is System.Windows.Media.SolidColorBrush outline &&
            outline.Color.R > outline.Color.G && outline.Color.R > outline.Color.B &&
            settings.Feedback.Foreground is System.Windows.Media.SolidColorBrush warning &&
            warning.Color.R > warning.Color.G && warning.Color.R > warning.Color.B &&
            Top(settings.Feedback)>=Top(settings.KeyField)+settings.KeyField.ActualHeight &&
            Top(settings.Feedback)+settings.Feedback.ActualHeight<Top(settings.ModelOption), "failed verification");
        Check(credentialChanges==0,"rejected credential resets settings");
        settings.KeyEntry.Password="sample-key-01";
        Check(settings.Feedback.Text=="" && settings.Feedback.Visibility==Visibility.Collapsed &&
            settings.KeyField.ReadLocalValue(Border.BorderBrushProperty)==DependencyProperty.UnsetValue,
            "editing after failure must remove the error and field highlight");
        Until(()=>Click(settings.Verify),()=>settings.Verify.IsEnabled);
        Check(services.Configured && settings.KeyEntry.Password=="" && ModelChoices(settings).Length == 2 &&
            settings.ModelOption.IsEnabled && settings.ModelText.Text=="未选择" && !settings.ThinkingOption.IsEnabled &&
            client.Translations==0 && keys.Read()=="sample-key-01","verification and encrypted save");
        CheckLevel(ThinkingLevel.Off, false);
        using (var unlisted = new TranslationEngines(keys, new DeepSeekClient(new SampleApi())))
        {
            var offline = new DeepSeekSettings(unlisted,null);
            var actions = offline.CreateModelMenu().Items;
            Check(offline.ModelOption.IsEnabled && actions.Count==1 && actions[0] is MenuItem { Header:"刷新模型" },
                "a saved credential without cached models must still allow refresh");
            Click(offline.ChangeKey);
            Check(!offline.ModelOption.IsEnabled, "editing a key without cached models must not open an empty menu");
            Click(offline.CancelChange);
            Check(offline.ModelOption.IsEnabled, "cancelling an edit should restore the refresh action");
            offline.Close();
        }
        Save(settings,372,(int)settings.Height,"cloud-connected.png");
        Check(settings.KeyState.Text=="已配置" && !settings.KeyState.Focusable && settings.KeyState.ContextMenu==null &&
            settings.KeyState.Visibility==Visibility.Visible && settings.ChangeKey.Visibility==Visibility.Visible &&
            settings.KeyField.Visibility==Visibility.Collapsed && settings.GetKey.Visibility==Visibility.Collapsed &&
            settings.Verify.Visibility==Visibility.Collapsed && settings.SaveSettings.IsDefault && !settings.Verify.IsDefault &&
            settings.KeyState.Foreground==settings.FindResource("Muted") && settings.CancelChange.Visibility==Visibility.Collapsed &&
            settings.FindName("Forget")==null && settings.FindName("KeyCheck")==null,
            "configured key should have a muted read-only status and one edit button");
        int beforeChange = client.Visits;
        Click(settings.ChangeKey);
        Check(settings.KeyTitle.Text=="API Key" && settings.KeyState.Visibility==Visibility.Collapsed &&
            settings.ChangeKey.Visibility==Visibility.Collapsed && settings.KeyField.Visibility==Visibility.Visible &&
            settings.KeyEntry.Password=="" && settings.GetKey.Visibility==Visibility.Collapsed &&
            settings.CancelChange.Visibility==Visibility.Visible && settings.Verify.Visibility==Visibility.Visible &&
            settings.Verify.IsDefault && !settings.SaveSettings.IsEnabled, "replace mode should start empty and hide the status");
        Check(!settings.CreateModelMenu().Items.OfType<MenuItem>().Any(item => Equals(item.Header,"刷新模型")),
            "editing must not offer a refresh with the previous key");
        Click(settings.Verify);
        Check(!settings.Confirmed && settings.Feedback.Text.Contains("粘贴") && client.Visits==beforeChange,
            "empty replacement submitted existing settings");
        settings.KeyEntry.Password="bad";
        Until(()=>Click(settings.Verify),()=>settings.Verify.IsEnabled);
        Check(settings.KeyField.Visibility==Visibility.Visible && keys.Read()=="sample-key-01" &&
            settings.Feedback.Text.Contains("无效") && credentialChanges==1, "failed replacement lost saved key state");
        Click(settings.CancelChange);
        Check(settings.KeyEntry.Password=="" && settings.KeyField.Visibility==Visibility.Collapsed &&
            settings.KeyState.Visibility==Visibility.Visible && settings.KeyState.Text=="已配置" &&
            settings.Feedback.Visibility==Visibility.Collapsed && !settings.SaveSettings.IsEnabled &&
            settings.ModelText.Text=="未选择" && settings.ModelOption.IsEnabled &&
            credentialChanges==1 && keys.Read()=="sample-key-01", "cancel should discard only the pending key");
        Click(settings.ChangeKey);
        settings.KeyEntry.Password="sample-key-02";
        Until(() => { Click(settings.Verify); Click(settings.CancelChange); }, () => settings.Verify.IsEnabled);
        Check(credentialChanges==1 && keys.Read()=="sample-key-01" && settings.KeyEntry.Password=="" &&
            settings.KeyField.Visibility==Visibility.Collapsed, "cancelling verification must keep the saved key");
        int beforeRefresh = client.Visits;
        var dropdown = settings.CreateModelMenu();
        Check(dropdown.PlacementTarget==settings.ModelOption && dropdown.Items[^1] is MenuItem { Header:"刷新模型" },
            "the model menu must end with a refresh action");
        Until(()=>Choose((MenuItem)dropdown.Items[^1]),()=>settings.Verify.IsEnabled);
        Check(credentialChanges==1 && settings.ModelsVerified && client.Visits==beforeRefresh+1 &&
            client.Translations==0 && !settings.Confirmed,"refresh must only fetch models with the saved key");
        home.ApplyPreferences(config);
        var menu = ModelChoices(settings);
        Check(menu.Length == 2 && menu[0] is { Tag: ModelNames.Flash, IsChecked:false } &&
            menu[1] is { Tag: ModelNames.Pro, IsChecked:false } &&
            menu.All(item=>Equals(item.Header,ModelNames.Full((string)item.Tag))), "home should list account models only");
        Select(0);
        Check(config.Model==ModelNames.Flash && settings.ContextOption.IsChecked==false && settings.ThinkingOption.IsEnabled,
            "cloud model selection and opt-in default");
        var selectedMenu = settings.CreateModelMenu();
        RenderPreview(selectedMenu,(int)selectedMenu.Width,0,"settings-model-menu.png",System.Windows.Media.Brushes.White);
        Check(((MenuItem)selectedMenu.Items[0]).ActualHeight>20 && ((MenuItem)selectedMenu.Items[^1]).ActualHeight>20,
            "the dropdown must render both the model choices and refresh action");
        // WPF sends the outside press to the captured menu before routing that same
        // physical press to the button underneath. A plain Click test misses this case.
        static void DismissMenu(ContextMenu menu, int stamp)
        {
            menu.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, stamp, MouseButton.Left)
                { RoutedEvent = Mouse.PreviewMouseDownOutsideCapturedElementEvent, Handled = true });
        }
        static bool PressRow(UIElement row, int stamp)
        {
            var e = new MouseButtonEventArgs(Mouse.PrimaryDevice, stamp, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent };
            row.RaiseEvent(e);
            return e.Handled;
        }
        DismissMenu(selectedMenu, 100);
        Check(PressRow(settings.ModelOption, 100), "same press reopened a dismissed menu");
        Check(!PressRow(settings.ModelOption, 101), "the next click should reopen the menu immediately");
        DismissMenu(selectedMenu, 102);
        Check(!PressRow(settings.ThinkingOption, 102), "dismissing a menu must allow the adjacent dropdown to open");
        DismissMenu(selectedMenu, 103);
        Check(!PressRow(settings.ModelOption, 104), "outside dismissal swallowed a later click");
        Check(settings.Draft == config && client.Visits == beforeRefresh + 1, "dismissal should not change settings or refresh models");
        CheckLevel(ThinkingLevel.Off, true);
        foreach (int index in new[] { 1, 2, 3, 0, 2 })
        {
            Choose((MenuItem)settings.CreateThinkingMenu().Items[index]);
            CheckLevel(levels[index], true);
        }
        ApplyDraft();
        Check(config.Thinking==ThinkingLevel.High && client.Visits==beforeRefresh+1 && client.Translations==0,
            "choosing a level must not submit a request");
        double Top(FrameworkElement element) => element.TranslatePoint(new Point(),(UIElement)settings.Content).Y;
        static bool Before(FrameworkElement left, FrameworkElement right) =>
            left.TranslatePoint(new Point(left.ActualWidth,0),right).X <= 0;
        Save(settings,340,300,"settings-narrow.png");
        Check(settings.KeyState.ActualWidth >= settings.KeyState.DesiredSize.Width - settings.KeyState.Margin.Left &&
            Before(settings.KeyTitle,settings.KeyState) &&
            Before(settings.KeyState,settings.ChangeKey),
            "key state clipped or overlapping the change button at minimum size");
        Check(Top(settings.KeySection)+settings.KeySection.ActualHeight<Top(settings.ModelOption) &&
            Top(settings.ModelOption)<Top(settings.ThinkingOption) && Top(settings.ThinkingOption)<Top(settings.SelectionOption) &&
            Top(settings.SelectionOption)<Top(settings.ContextOption),
            "unexpected settings row order");
        Check(Before(settings.ModelTitle,settings.ModelOption) && settings.ModelOption.ActualWidth>=160 &&
            Before(settings.ThinkingTitle,settings.ThinkingOption) &&
            settings.ThinkingOption.ActualWidth==settings.ModelOption.ActualWidth &&
            settings.ModelOption.ActualWidth==settings.EngineOption.ActualWidth,
            "all three dropdowns must align at the minimum width");
        double narrowKeyTop = Top(settings.KeyTitle), narrowToggleTop = Top(settings.SelectionOption);
        Click(settings.ChangeKey);
        Save(settings,340,300,"settings-replace-narrow.png");
        Check(settings.KeyField.ActualWidth > 90 && Before(settings.KeyTitle,settings.KeyField) &&
            Before(settings.KeyField,settings.Verify) && Before(settings.Verify,settings.CancelChange) &&
            Math.Abs(Top(settings.KeyField)-Top(settings.Verify))<=1 &&
            Math.Abs(Top(settings.KeyTitle)-narrowKeyTop)<=1 && Math.Abs(Top(settings.SelectionOption)-narrowToggleTop)<=1,
            "replacement controls overlapped at minimum width");
        Save(settings,372,(int)settings.Height,"settings-replace.png");
        double modelTop = Top(settings.ModelOption), keyTop = Top(settings.KeyTitle), toggleTop = Top(settings.SelectionOption);
        Click(settings.CancelChange);
        Save(settings,372,(int)settings.Height,"settings-selected.png");
        Check(Math.Abs(Top(settings.ModelOption)-modelTop)<=1 && Math.Abs(Top(settings.KeyTitle)-keyTop)<=1 &&
            Math.Abs(Top(settings.SelectionOption)-toggleTop)<=1 &&
            settings.Draft.Thinking==ThinkingLevel.High && settings.Draft.Model==ModelNames.Flash,
            "inline editing should preserve row positions and the model draft");
        Check(settings.SaveSettings.ActualWidth>=320 && Top(settings.ContextOption)+settings.ContextOption.ActualHeight<=Top(settings.SaveSettings),
            "the full-width save action should be below both switches at the default size");
        var confirm = new DeepSeekSettings(services, null, config, true);
        var invalid = new DeepSeekSettings(services, null, new TranslationPreferences(ModelNames.Pro, ThinkingLevel.Max)
            { CloudContext = true });
        Click(invalid.ChangeKey);
        invalid.KeyEntry.Password="bad-test";
        Until(()=>Click(invalid.Verify),()=>invalid.Verify.IsEnabled);
        foreach (var (width,height,name) in new[] { (372,(int)invalid.Height,"settings-key-error.png"),(340,300,"settings-key-error-narrow.png") })
        {
            Save(invalid,width,height,name);
            var offset = invalid.Feedback.TranslatePoint(new Point(),invalid.KeyField);
            Check(invalid.Feedback.Text.Contains("无效") && Math.Abs(offset.X)<=1 &&
                offset.Y>=invalid.KeyField.ActualHeight && offset.Y<=invalid.KeyField.ActualHeight+12 &&
                invalid.Feedback.TranslatePoint(new Point(0,invalid.Feedback.ActualHeight),invalid.ModelOption).Y<0 &&
                Before(invalid.KeyField,invalid.Verify) && Before(invalid.Verify,invalid.CancelChange) &&
                !invalid.SaveSettings.IsEnabled && invalid.ContextOption.IsChecked==true,
                "replacement error must align below the editor and above the model without changing preferences");
        }
        Click(invalid.CancelChange);
        Save(invalid,372,(int)invalid.Height,"settings-c-configured.png");
        Check(invalid.KeyState.Visibility==Visibility.Visible && invalid.KeyEntry.Password=="" &&
            invalid.Draft.Model==ModelNames.Pro && invalid.ContextOption.IsChecked==true &&
            invalid.CreateThinkingMenu().Items.OfType<MenuItem>().Single(b=>b.IsChecked).Tag is ThinkingLevel.Max,
            "cancelling the failed key replacement must restore the configured panel and selected level");
        invalid.Close();
        Check(confirm.KeyState.Text=="已配置" && confirm.KeyEntry.Password=="", "reopened settings lost key status");
        int visits = client.Visits;
        confirm.ContextOption.IsChecked = true;
        Click(confirm.SaveSettings);
        Check(confirm.Confirmed && confirm.Draft.CloudContext && !confirm.SelectionEnabled &&
            confirm.Draft.Thinking == ThinkingLevel.High && visits == client.Visits, "confirm without replacing key");
        home.Entry.Text="The editor is inviting reviewers.";
        Until(()=>Click(home.TranslateButton),()=>home.HasResult);
        Check(home.Result.Text=="编辑正在邀请审稿人。" && Equals(home.TranslateButton.Content, "重译"),
            "streamed text only");
        settings.ContextOption.IsChecked = true; ApplyDraft();
        Check(config.CloudContext && home.Result.Text=="编辑正在邀请审稿人。", "context preference discarded result");
        settings.ContextOption.IsChecked = false; ApplyDraft();
        Check(!config.CloudContext && client.Translations == 1, "context opt-out triggered a request");
        Save(home,534,550,"cloud-home.png");
        Until(()=>Click(home.TranslateButton),()=>home.HasResult);
        Check(home.Result.Text=="编辑目前正在邀请审稿人。","alternate");
        Click(home.TranslateButton);
        Check(home.Result.Text=="编辑正在邀请审稿人。" && client.Translations==2,"replay");
        Select(1);
        CheckLevel(ThinkingLevel.Off, true);
        Check(config.Model==ModelNames.Pro && config.Thinking==ThinkingLevel.Off &&
            home.Result.Text=="编辑正在邀请审稿人。" && home.Entry.Text.StartsWith("The") &&
            home.HasResult && Equals(home.TranslateButton.Content,"重译") && client.Translations==2,
            "a model change must preserve the translation until manual retranslation");
        client.Block=true;
        int before=client.Visits;
        Until(()=>Click(home.TranslateButton),()=>client.Visits>before);
        Select(0);
        CheckLevel(ThinkingLevel.High, true);
        Check(config.Model==ModelNames.Flash && config.Thinking==ThinkingLevel.High &&
            home.HasResult && home.Result.Text=="编辑正在邀请审稿人。" && Equals(home.TranslateButton.Content, "重译"),
            "model switch during work must restore the last complete translation and its own level");
        popup.ApplyModels(ModelNames.Pro,ThinkingLevel.High,services.Models,true);
        Check(popup.ModelOptions.Children.Count==2 && popup.ModelLabel.Text=="模型" &&
            popup.LevelLabel.Text=="深度" && popup.ThinkingButton.IsEnabled, "overlay choices");
        foreach (Button option in popup.ModelOptions.Children)
        {
            Check(option.ToolTip == null, "Flash and Pro rows should not display hover hints");
            Check(option.Tag is string id && ModelNames.IsCloudId(id) &&
                NoLocalLabel(option.Content + " " + AutomationProperties.GetName(option)),
                "overlay offered a local model");
        }
        SavePicker(popup.ModelPopup,"cloud-picker.png");
        SavePicker(popup.ChoicePopup,"cloud-model-options.png");
        SavePicker(popup.EffortPopup,"cloud-effort.png");
        Check(popup.ThinkingButton.FontFamily.Equals(popup.Output.FontFamily) &&
            ((Button)popup.ModelOptions.Children[0]).FontFamily.Equals(popup.Output.FontFamily) &&
            ((Button)popup.LevelOptions.Children[0]).FontFamily.Equals(popup.Output.FontFamily),
            "detached pickers should use the floating window font");
        Check(popup.ModelOptions.ActualHeight > 50 && popup.ThinkingButton.ActualHeight>0 &&
            popup.LevelOptions.Children.Count==4 && popup.LevelOptions.ActualHeight>100, "menu content clipped");
        string chosen="";
        var thinking=ThinkingLevel.Off;
        int changes=0;
        popup.ModelRequested+=(id,reasoning)=>{changes++;chosen=id;thinking=reasoning;};
        Click((Button)popup.ModelOptions.Children[1]);
        Check(changes==0, "reselecting current model requested another translation");
        Click((Button)popup.ModelOptions.Children[0]);
        Check(changes==1 && chosen==ModelNames.Flash && thinking==ThinkingLevel.High &&
            popup.Card.Visibility==Visibility.Visible, "overlay change request");
        popup.ApplyModels(ModelNames.Flash,ThinkingLevel.High,services.Models,true,true);
        for (int i=0;i<levels.Length;i++)
        {
            var option=(Button)popup.LevelOptions.Children[i];
            Check(option.Tag is ThinkingLevel level && level==levels[i],"overlay ordered levels");
            Click(option);
            Check(changes==i+2 && chosen==ModelNames.Flash && thinking==levels[i],
                "level change must emit exactly one request");
            popup.ApplyModels(chosen,thinking,services.Models,true,true);
            Click((Button)popup.LevelOptions.Children[i]);
            Check(changes==i+2 && popup.LevelLabel.Text==labels[i],
                "reselecting current level requested another translation");
        }
        Click(settings.ChangeKey);
        settings.KeyEntry.Password="sample-key-02";
        settings.ContextOption.IsChecked=true;
        Until(()=>Click(settings.Verify),()=>settings.Verify.IsEnabled);
        Check(credentialChanges==2 && keys.Read()=="sample-key-02" && !settings.Confirmed &&
            settings.KeyEntry.Password=="" && settings.KeyField.Visibility==Visibility.Collapsed &&
            settings.ContextOption.IsChecked==false && !settings.Draft.CloudContext &&
            settings.Draft.Model==ModelNames.Flash && settings.SaveSettings.IsEnabled, "verified replacement");
        Click(settings.SaveSettings);
        Check(settings.Confirmed,"saving settings after key replacement");
        // The new account has no access to Flash. Require an explicit choice before closing.
        var switched = new DeepSeekSettings(services, null, settings.Draft);
        switched.CredentialChanged+=()=>credentialChanges++;
        var oldFlash = ModelChoices(switched)[0];
        client.ProOnly = true;
        Click(switched.ChangeKey);
        switched.KeyEntry.Password="sample-key-01";
        Until(()=>Click(switched.Verify),()=>switched.Verify.IsEnabled);
        var available = ModelChoices(switched);
        Check(!switched.Confirmed && credentialChanges==3 && keys.Read()=="sample-key-01" &&
            switched.ModelText.Text=="未选择" && switched.ModelOption.IsEnabled &&
            !switched.ThinkingOption.IsEnabled && !switched.ContextOption.IsEnabled &&
            available.Length==1 && available[0] is { Tag: ModelNames.Pro, IsChecked:false },
            "replacement account must not retain or silently replace an unavailable model");
        int afterSwitch = client.Visits;
        Click(switched.SaveSettings);
        Check(!switched.Confirmed && switched.Feedback.Text.Contains("选择") && client.Visits==afterSwitch,
            "an invalid selection must not close settings or resubmit the replacement key");
        Choose(available[0]);
        Choose(oldFlash);
        Check(switched.Draft.Model==ModelNames.Pro, "a stale dropdown must not restore an unavailable model");
        Click(switched.SaveSettings);
        Check(switched.Confirmed && switched.Draft.Model==ModelNames.Pro && client.Visits==afterSwitch,
            "choosing a valid model should finish setup without another request");
        services.Disconnect();
        Check(!services.Configured && keys.Read()==null, "disconnect");
        home.ApplyPreferences(new TranslationPreferences());
        popup.ApplyModels("", ThinkingLevel.Off, services.Models, services.Configured);
        var preset = new DeepSeekSettings(services,ModelNames.Pro);
        Check(services.Models.Length == 0 && preset.CreateModelMenu().Items.Count == 0 &&
            popup.ModelOptions.Children.Count == 0 && !popup.ThinkingButton.IsEnabled &&
            NoLocalLabel(popup.ModelLabel.Text),
            "disconnect left active choices or fell back to a local model");
        preset.KeyEntry.Password="sample-key-01";
        Until(()=>Click(preset.Verify),()=>preset.Verify.IsEnabled);
        Check(!preset.Confirmed && services.Configured, "key validation must not commit unrelated settings");
        Click(preset.SaveSettings);
        Check(preset.Confirmed && preset.Draft.Model==ModelNames.Pro && services.Configured,"lost requested model on initial setup");
        popup.ApplyModels(ModelNames.Pro, ThinkingLevel.Off, services.Models, services.Configured);
        var restricted = ModelChoices(preset);
        Check(restricted.Length == 1 && restricted[0] is { Tag: ModelNames.Pro, IsChecked:true } &&
            popup.ModelOptions.Children.Count == 1 && popup.ModelOptions.Children[0] is Button { Tag: ModelNames.Pro },
            "model lists ignored the replacement account's available models");
        services.Disconnect();
        File.WriteAllBytes(keyPath, [1, 2, 3]);
        using var damaged = new TranslationEngines(keys, new DeepSeekClient(new SampleApi()));
        var recovery = new DeepSeekSettings(damaged, null);
        Check(recovery.KeyState.Text=="读取失败" && recovery.KeyState.Visibility==Visibility.Collapsed &&
            recovery.KeyField.Visibility==Visibility.Visible && recovery.ChangeKey.Visibility==Visibility.Collapsed &&
            recovery.GetKey.Visibility==Visibility.Collapsed && damaged.KeyError != null &&
            recovery.Feedback.Text==damaged.KeyError,
            "unreadable credentials should be distinct from a first install");
        damaged.Disconnect();
        Check(client.Translations==2,"unexpected paid request");
    }
}
