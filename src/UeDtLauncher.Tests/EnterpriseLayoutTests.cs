using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using UeDtLauncher.Gui;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(UeDtLauncher.Tests.EnterpriseTestApplication))]
namespace UeDtLauncher.Tests;
public class EnterpriseTestApplication : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<UeDtLauncher.Gui.App>().UseSkia().UseHeadless(new() { UseHeadlessDrawing=false });
}
public class EnterpriseLayoutTests
{
    public static IEnumerable<object[]> Viewports => from dev in new[]{false,true} from pixels in new[]{(1280,720),(1366,768),(1920,1080)} from scale in new[]{1,1.25,1.5}
        select new object[]{dev,pixels.Item1,pixels.Item2,scale};
    private static MainWindow Create(bool developer,double textScale=1)
    {
        var model=new LauncherDashboardViewModel(developer?LauncherEdition.Developer:LauncherEdition.General) { Config=new LauncherConfig {ClientProfile=developer?"developer":"general",Projects=[new(){ProjectId="demo",DisplayName="포스코DX 디지털 트윈 프로젝트 — 긴 프로젝트 이름 접근성 확인",Description="릴리스 설명"}]},GeneralState=GeneralLauncherState.Ready };
        return new(new("/nonexistent/fixture.json",LauncherConfigSource.Missing,false),model,new(textScale,false),false);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void LauncherIdentityRemainsVisibleAcrossDpiChanges(bool developer)
    {
        var window = Create(developer);
        var changeScaling = typeof(TopLevel).GetMethod("HandleScalingChanged",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        Bitmap? artwork = null;
        try
        {
            window.Show();
            foreach (var scale in new[] { 1.0, 1.25, 1.5, 2.0, 1.0 })
            {
                changeScaling.Invoke(window, [scale]);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var image = window.GetLogicalDescendants().OfType<Image>()
                    .Single(control => AutomationProperties.GetAutomationId(control) == "launcher-mark");
                var bitmap = Assert.IsType<Bitmap>(image.Source);
                Assert.Equal(40, image.Bounds.Width);
                Assert.Equal(image.Bounds.Width, image.Bounds.Height);
                Assert.Equal(bitmap.PixelSize.Width, bitmap.PixelSize.Height);
                Assert.True(bitmap.PixelSize.Width >= Math.Ceiling(image.Bounds.Width * scale));
                artwork ??= bitmap;
                Assert.Same(artwork, bitmap);
                Assert.NotNull(window.Icon);
                Assert.Equal(developer ? "DT Launcher (개발자)" : "DT Launcher", window.Title);
                var labels = window.GetLogicalDescendants().OfType<TextBlock>().ToArray();
                var subtitle = Assert.Single(labels, text => AutomationProperties.GetAutomationId(text) == "launcher-subtitle");
                Assert.Equal("디지털 트윈 런처", subtitle.Text);
                Assert.Equal(subtitle.Text, AutomationProperties.GetName(subtitle));
                Assert.Equal(MainWindow.LauncherDisplayVersion, labels
                    .Single(text => AutomationProperties.GetAutomationId(text) == "launcher-version").Text);
                Assert.DoesNotContain(window.GetLogicalDescendants().OfType<Control>(),
                    control => AutomationProperties.GetAutomationId(control) == "brand-logo");
            }

            var dialog = window.ShowEnterpriseSettings(developer);
            if (!developer)
            {
                var tabs = dialog.GetLogicalDescendants().OfType<TabControl>().Single();
                tabs.SelectedItem = Assert.IsAssignableFrom<IEnumerable<TabItem>>(tabs.ItemsSource)
                    .Single(item => AutomationProperties.GetAutomationId(item) == "settings-tab-info");
            }
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text == MainWindow.LauncherDisplayVersion && text.IsEffectivelyVisible);
            var product = Assert.Single(dialog.GetVisualDescendants().OfType<TextBlock>(),
                text => AutomationProperties.GetAutomationId(text) == "launcher-info-subtitle");
            Assert.Equal("디지털 트윈 런처", product.Text);
            Assert.Equal(product.Text, AutomationProperties.GetName(product));
            dialog.Close();
        }
        finally { window.Close(); }
        AssertBitmapReleased(Assert.IsType<Bitmap>(artwork));
    }

    private static void AssertBitmapReleased(Bitmap bitmap)
    {
        // Avalonia clears the native reference on Dispose without a typed Bitmap accessor error.
        var platformReference = typeof(Bitmap).GetProperty("PlatformImpl",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        var reference = platformReference.GetValue(bitmap);
        Assert.NotNull(reference);
        Assert.Null(platformReference.PropertyType.GetProperty("Item")!.GetValue(reference));
    }
    [AvaloniaTheory][MemberData(nameof(Viewports))]
    public void LayoutKeepsActionsWithinViewport(bool developer,int pixelWidth,int pixelHeight,double scale)
    {
        var width=pixelWidth/scale;var height=pixelHeight/scale;
        var window=Create(developer);window.Show();window.Width=width;window.Height=height;Dispatcher.UIThread.RunJobs();
        try
        {
            var button=window.GetVisualDescendants().OfType<Button>().Single(c=>AutomationProperties.GetAutomationId(c)=="primary-action");
            var point=button.TranslatePoint(default,window)!.Value;
            Assert.True(point.X>=0 && point.Y>=0);
            Assert.True(point.X+button.Bounds.Width<=window.ClientSize.Width+1);
            Assert.True(point.Y+button.Bounds.Height<=window.ClientSize.Height+1);
            Assert.All(window.GetLogicalDescendants().OfType<Button>(),b=>Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(b))));
        }
        finally {window.Close();}
    }
    [AvaloniaFact]
    public void SettingsDialogHasSafeFocusAndEscapeClosesWithoutApplying()
    {
        var window=Create(true);window.Show();Dispatcher.UIThread.RunJobs();
        try
        {
            var button=window.GetVisualDescendants().OfType<Button>().Single(c=>AutomationProperties.GetAutomationId(c)=="settings");button.Focus();
            var dialog=window.ShowEnterpriseSettings(true);Dispatcher.UIThread.RunJobs();
            var cancel=dialog.GetVisualDescendants().OfType<Button>().Single(c=>AutomationProperties.GetAutomationId(c)=="dialog-cancel");
            Assert.True(cancel.IsFocused);Assert.True(cancel.IsCancel);
            Assert.All(dialog.GetVisualDescendants().OfType<Button>(),b=>Assert.False(b.IsDefault));
            dialog.KeyPressQwerty(Avalonia.Input.PhysicalKey.Escape,Avalonia.Input.RawInputModifiers.None);Dispatcher.UIThread.RunJobs();Assert.False(dialog.IsVisible);Assert.True(button.IsFocused);
        }
        finally {window.Close();}
    }
    [AvaloniaTheory][InlineData(false)][InlineData(true)]
    public void LargeTextAndHighContrastPreservePrimaryAndAutomation(bool developer)
    {
        var model=new LauncherDashboardViewModel(developer?LauncherEdition.Developer:LauncherEdition.General) {Config=new LauncherConfig {ClientProfile=developer?"developer":"general",Projects=[new(){ProjectId="demo",DisplayName="긴 한글 프로젝트 이름 접근성"}]},GeneralState=GeneralLauncherState.Ready};
        var window=new MainWindow(new("/nonexistent/fixture.json",LauncherConfigSource.Missing,false),model,new(2,true),false);
        window.Show();window.Width=854;window.Height=480;Dispatcher.UIThread.RunJobs();
        try
        {
            Assert.Equal(Avalonia.Media.Brushes.Black,window.Background);
            var primary=window.GetLogicalDescendants().OfType<Button>().Single(c=>AutomationProperties.GetAutomationId(c)=="primary-action");
            primary.Focus(Avalonia.Input.NavigationMethod.Tab);Dispatcher.UIThread.RunJobs();Assert.Equal(3,primary.BorderThickness.Left);
            var point=primary.TranslatePoint(default,window)!.Value;Assert.True(point.Y+primary.Bounds.Height<=window.ClientSize.Height+1);
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(primary)));
            var settings=window.GetLogicalDescendants().OfType<Button>().Single(c=>AutomationProperties.GetAutomationId(c)=="settings");
            var settingsPoint=settings.TranslatePoint(default,window)!.Value;
            Assert.True(settingsPoint.X+settings.Bounds.Width<=window.ClientSize.Width+1);
        }
        finally {window.Close();}
    }
    [AvaloniaFact]
    public void KeyboardProjectSelectionKeepsFocusOnNewSelection()
    {
        var model=new LauncherDashboardViewModel(LauncherEdition.Developer) {Config=new LauncherConfig {ClientProfile="developer",Projects=[new(){ProjectId="a",DisplayName="A"},new(){ProjectId="b",DisplayName="B"}]},GeneralState=GeneralLauncherState.Ready};
        var window=new MainWindow(new("/nonexistent/fixture.json",LauncherConfigSource.Missing,false),model,new(),false);
        window.Show();window.Width=1280;Dispatcher.UIThread.RunJobs();
        try
        {
            window.GetVisualDescendants().OfType<ListBoxItem>().Single(c=>AutomationProperties.GetAutomationId(c)=="project-a").Focus();
            window.KeyPressQwerty(Avalonia.Input.PhysicalKey.ArrowDown,Avalonia.Input.RawInputModifiers.None);Dispatcher.UIThread.RunJobs();
            Assert.Equal("b",model.SelectedProject.ProjectId);
            Assert.Equal("project-b",AutomationProperties.GetAutomationId((Control)window.FocusManager!.GetFocusedElement()!));
        }
        finally {window.Close();}
    }
    [AvaloniaFact]
    public void ResizingKeepsMaintenanceExpansionAndDetailsTab()
    {
        var window=Create(true);window.Show();window.Width=1000;Dispatcher.UIThread.RunJobs();
        try
        {
            window.GetLogicalDescendants().OfType<Expander>().Single(c=>AutomationProperties.GetAutomationId(c)=="maintenance").IsExpanded=true;
            window.GetLogicalDescendants().OfType<TabControl>().Single().SelectedIndex=1;
            window.Width=1200;Dispatcher.UIThread.RunJobs();window.Width=1000;Dispatcher.UIThread.RunJobs();
            Assert.True(window.GetLogicalDescendants().OfType<Expander>().Single(c=>AutomationProperties.GetAutomationId(c)=="maintenance").IsExpanded);
            Assert.Equal(1,window.GetLogicalDescendants().OfType<TabControl>().Single().SelectedIndex);
        }
        finally {window.Close();}
    }
    [AvaloniaFact]
    public void OpenDialogFollowsContrastAndRestoresPrimaryPalette()
    {
        var window=Create(false);window.Show();Dispatcher.UIThread.RunJobs();
        var dialog=window.ShowEnterpriseSettings(false);Dispatcher.UIThread.RunJobs();
        try
        {
            var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            var prefs=typeof(MainWindow).GetField("_preferences",flags)!;
            var refresh=typeof(MainWindow).GetMethod("RefreshOpenDialogs",flags)!;
            prefs.SetValue(window,new LauncherUiPreferences(1,true));refresh.Invoke(window,null);
            Assert.Equal(Avalonia.Media.Brushes.Black,dialog.Background);
            var primary=dialog.GetLogicalDescendants().OfType<Button>().Single(b=>AutomationProperties.GetAutomationId(b)=="dialog-confirm");
            Assert.Equal(Avalonia.Media.Brushes.White,primary.Foreground);
            prefs.SetValue(window,new LauncherUiPreferences());refresh.Invoke(window,null);
            Assert.Equal(LauncherVisualTokens.Accent,((Avalonia.Media.ISolidColorBrush)primary.Background!).Color);
            Assert.All(primary.GetVisualDescendants().OfType<TextBlock>(),text=>Assert.Equal(Avalonia.Media.Brushes.White,text.Foreground));
        }
        finally{dialog.Close();window.Close();}
    }
    [AvaloniaFact]
    public void RuntimeBlockedKeepsDeveloperMutationsDisabled()
    {
        var model=new LauncherDashboardViewModel(LauncherEdition.Developer) {Config=new LauncherConfig {ClientProfile="developer",Projects=[new(){ProjectId="demo",DisplayName="demo"}]},GeneralState=GeneralLauncherState.RuntimeBlocked};
        var window=new MainWindow(new("/nonexistent/fixture.json",LauncherConfigSource.Missing,false),model,new(),false);
        window.Show();Dispatcher.UIThread.RunJobs();
        try
        {
            foreach(var id in new[]{"primary-action","update","repair","rollback"})
                Assert.False(window.GetLogicalDescendants().OfType<Button>().Single(c=>AutomationProperties.GetAutomationId(c)==id).IsEnabled);
            Assert.True(window.GetLogicalDescendants().OfType<Button>().Single(c=>AutomationProperties.GetAutomationId(c)=="status-check").IsEnabled);
        }
        finally{window.Close();}
    }
    [AvaloniaFact]
    public void InitialExactVersionAttachmentDoesNotStartAnOperation()
    {
        var model=new LauncherDashboardViewModel(LauncherEdition.Developer) {Config=new LauncherConfig {ClientProfile="developer",DistributionServerUrl="https://fixture.invalid",VersionPolicy="exact",RequestedVersion="1.0.0",Projects=[new(){ProjectId="demo",DisplayName="demo"}]},GeneralState=GeneralLauncherState.Ready};
        var window=new MainWindow(new("/nonexistent/fixture.json",LauncherConfigSource.Missing,false),model,new(),false);
        window.Show();Dispatcher.UIThread.RunJobs();
        try {Assert.Equal(GeneralLauncherState.Ready,model.GeneralState);Assert.False(model.Running);}
        finally {window.Close();}
    }
    [AvaloniaFact]
    public void ResizingPreservesFocusedSearchText()
    {
        var window=Create(true);window.Show();window.Width=1280;Dispatcher.UIThread.RunJobs();
        try
        {
            var box=window.GetVisualDescendants().OfType<TextBox>().Single(c=>AutomationProperties.GetAutomationId(c)=="project-search");
            box.Text="디지털";box.Focus();box.CaretIndex=2;
            window.Width=1000;Dispatcher.UIThread.RunJobs();
            Assert.Equal("status-check",AutomationProperties.GetAutomationId((Control)window.FocusManager!.GetFocusedElement()!));
            window.Width=1280;Dispatcher.UIThread.RunJobs();
            var restored=window.GetVisualDescendants().OfType<TextBox>().Single(c=>AutomationProperties.GetAutomationId(c)=="project-search");
            Assert.Equal("디지털",restored.Text);
        }
        finally {window.Close();}
    }
    [AvaloniaFact]
    public void AnnouncementRetainsPeerAndDoesNotRepeatByteTicks()
    {
        var window=Create(true);window.Show();window.Width=1280;Dispatcher.UIThread.RunJobs();
        try
        {
            var flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
            var model=(LauncherOperationPresentation)typeof(MainWindow).GetField("_presentation",flags)!.GetValue(window)!;
            var refresh=typeof(MainWindow).GetMethod("RefreshPresentation",flags)!;
            var announcer=window.GetLogicalDescendants().OfType<TextBlock>().Single(c=>AutomationProperties.GetAutomationId(c)=="operation-announcement");
            var peer=Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(announcer);var changes=0;
            Assert.Same(peer,Avalonia.Automation.Peers.ControlAutomationPeer.FromElement(announcer));
            Assert.Equal(AutomationLiveSetting.Polite,peer.GetLiveSetting());
            peer.PropertyChanged+=(_,e)=>{if(e.Property==AutomationElementIdentifiers.NameProperty)changes++;};
            model.Begin(LauncherUiOperation.Update);model.Stage("Download");refresh.Invoke(window,null);var before=changes;
            Assert.True(before>0);
            for(var i=0;i<10;i++){model.Title="download "+i;model.Percent=i;refresh.Invoke(window,null);}
            Assert.Equal(before,changes);
            model.ErrorCode="storage-failed";model.Title="새 오류 안내";refresh.Invoke(window,null);
            Assert.Equal("새 오류 안내",peer.GetName());Assert.True(changes>before);
            window.Width=1000;Dispatcher.UIThread.RunJobs();
            Assert.Same(announcer,window.GetLogicalDescendants().OfType<TextBlock>().Single(c=>AutomationProperties.GetAutomationId(c)=="operation-announcement"));
            Assert.Same(peer,Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(announcer));
            Assert.Equal("새 오류 안내",announcer.Text);
            before=changes;model.Complete("파일 복구 완료");refresh.Invoke(window,null);
            Assert.Equal("파일 복구 완료",peer.GetName());Assert.True(changes>before);
            before=changes;refresh.Invoke(window,null);Assert.Equal(before,changes);
        }
        finally {window.Close();}
    }
}
