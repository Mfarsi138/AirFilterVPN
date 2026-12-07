#if ANDROID
using Android.Content.PM;

namespace AirFilter;

public partial class MainPage
{
    private sealed record InstalledApp(string Package, string Label, bool IsSystem);

    private static async Task<InstalledApp[]> FindAndroidAppsAsync() => await Task.Run(() =>
    {
        var manager = global::Android.App.Application.Context.PackageManager!;
        return manager.GetInstalledApplications(PackageInfoFlags.MatchAll)
            .Where(item => !string.IsNullOrEmpty(item.PackageName) && item.PackageName != AppInfo.PackageName)
            .Select(item => new InstalledApp(item.PackageName!, item.LoadLabel(manager) ?? item.PackageName!,
                item.Flags.HasFlag(ApplicationInfoFlags.System)))
            .OrderBy(item => item.Label, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    });

    private async Task ManageAndroidAppsAsync(List<string> list, bool triggers)
    {
        var apps = await FindAndroidAppsAsync();
        var search = new SearchBar { Placeholder = T("Search apps", "جست‌وجوی برنامه‌ها"), TextColor = Ink, PlaceholderColor = Quiet };
        var system = new CheckBox { Color = Sky };
        var collection = new CollectionView { SelectionMode = SelectionMode.None };
        void Filter()
        {
            var value = search.Text?.Trim() ?? "";
            collection.ItemsSource = apps.Where(app => (system.IsChecked || !app.IsSystem || list.Contains(app.Package)) &&
                (app.Label.Contains(value, StringComparison.OrdinalIgnoreCase) || app.Package.Contains(value, StringComparison.OrdinalIgnoreCase))).ToArray();
        }
        collection.ItemTemplate = new DataTemplate(() =>
        {
            var name = Text("", Ink, 15, bold: true);
            name.LineBreakMode = LineBreakMode.TailTruncation;
            var package = Text("", Quiet, 12);
            package.LineBreakMode = LineBreakMode.TailTruncation;
            var toggle = new Switch { OnColor = Sky, VerticalOptions = LayoutOptions.Center };
            InstalledApp? current = null;
            var row = new Grid
            {
                Padding = new Thickness(5, 6), ColumnSpacing = 6,
                ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            };
            row.Add(new VerticalStackLayout { Children = { name, package } }, 0);
            row.Add(toggle, 1);
            row.BindingContextChanged += (_, _) =>
            {
                current = null;
                if (row.BindingContext is not InstalledApp app) return;
                name.Text = app.Label;
                package.Text = app.Package;
                SemanticProperties.SetDescription(toggle, app.Label);
                toggle.IsToggled = triggers ? list.Contains(app.Package) : !list.Contains(app.Package);
                current = app;
            };
            toggle.Toggled += (_, e) =>
            {
                if (current is null) return;
                var store = triggers ? e.Value : !e.Value;
                if (store && !list.Contains(current.Package)) list.Add(current.Package);
                if (!store) list.Remove(current.Package);
                settings.Save(settingsFile);
                AndroidTunnel.UpdateAutomaticConnection(settings);
            };
            return row;
        });
        search.TextChanged += (_, _) => Filter();
        system.CheckedChanged += (_, _) => Filter();
        var controls = new VerticalStackLayout
        {
            Spacing = 6,
            Children =
            {
                Text(triggers ? T("Automatic connection apps", "برنامه‌های اتصال خودکار") : T("Apps that use VPN", "برنامه‌های دارای VPN"), Ink, 23, bold: true),
                search, Row(system, Text(T("Show system apps", "نمایش برنامه‌های سیستمی"), Quiet, 13)),
            },
        };
        if (!triggers)
        {
            Task ApplyAll(bool useVpn)
            {
                list.Clear();
                if (!useVpn) list.AddRange(apps.Select(app => app.Package));
                settings.Save(settingsFile);
                AndroidTunnel.UpdateAutomaticConnection(settings);
                Filter();
                return Task.CompletedTask;
            }
            controls.Children.Add(Row(Action(T("VPN for all", "VPN برای همه"), () => ApplyAll(true)),
                Action(T("Direct for all", "مستقیم برای همه"), () => ApplyAll(false))));
        }
        var layout = new Grid
        {
            Padding = 16, RowSpacing = 8,
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto) },
        };
        layout.Add(controls, 0, 0);
        layout.Add(collection, 0, 1);
        layout.Add(Action(T("Done", "تمام"), async () => await Navigation.PopModalAsync()), 0, 2);
        var page = new ContentPage { Content = layout, BackgroundColor = Dark, FlowDirection = FlowDirection };
        page.Disappearing += (_, _) => BuildPage();
        Filter();
        await Navigation.PushModalAsync(page);
    }
}
#endif
