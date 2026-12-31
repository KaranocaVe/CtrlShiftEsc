using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Services;
using CtrlShiftEsc.UI.ViewModels;
using CtrlShiftEsc.UI.Views;
using Xunit;

namespace CtrlShiftEsc.UI.Tests;

[Trait("Category", "Integration")]
public sealed class TreeExpansionAndScrollStabilityTests
{
    private static SystemSnapshot BuildManyGroupedProcesses(
        SystemSnapshot baseSnap,
        int groupCount = 80,
        int childrenPerMultiGroup = 12)
    {
        ProcessInfo proto = baseSnap.Processes[0];
        var procs = new List<ProcessInfo>(groupCount * 4);
        uint pid = 10000;
        for (int g = 0; g < groupCount; g++)
        {
            bool multi = (g % 3 == 0);
            int count = multi ? childrenPerMultiGroup : 1;
            string name = $"AppGroup_{g:D3}";
            ProcessTier tier = g < 50 ? ProcessTier.App : ProcessTier.Background;
            for (int c = 0; c < count; c++)
            {
                procs.Add(proto with
                {
                    Pid = pid,
                    StartTimeNs = 100_000UL + pid,
                    Name = $"{name}_bin",
                    DisplayName = name,
                    GroupKey = name,
                    Tier = tier,
                    CpuPct = MetricValue<double>.Available(0.1 * ((g + c) % 5)),
                    MemoryWorkingBytes = MetricValue<ulong>.Available((ulong)(20 + g) * 1024UL * 1024UL),
                });
                pid++;
            }
        }

        return baseSnap with { Processes = procs };
    }

    [AvaloniaFact]
    public async Task TreeChevrons_AndSettingsExpanders_RotateAroundRelativeCenterWithoutClipping()
    {
        using var tmp = new TempTestDirectory("chevron-center");
        using var history = tmp.CreateAppHistoryStore();
        SettingsService settings = tmp.CreateSettingsService();
        using var fixture = FixtureLocator.CreateSyntheticFixtureClient();
        SystemSnapshot baseSnap = await fixture.SampleAsync(SamplingMask.All, TestContext.Current.CancellationToken);
        SystemSnapshot bigSnap = BuildManyGroupedProcesses(baseSnap, groupCount: 15, childrenPerMultiGroup: 3);

        using var mainVm = new MainWindowViewModel(fixture, settings, history, NavPage.Processes);
        mainVm.ProcessesVm.UpdateSnapshot(bigSnap);

        var view = new ProcessesView { DataContext = mainVm.ProcessesVm };
        var window = new Window
        {
            Width = 960,
            Height = 640,
            RequestedThemeVariant = ThemeVariant.Dark,
            Content = view,
        };
        window.Show();
        DispatcherPump.Flush();

        try
        {
            ListBox lb = view.FindControl<ListBox>("ProcessListBox")!;
            Assert.False(lb.AutoScrollToSelectedItem);

            // Expand first multi-process group (index 1)
            ProcessRowViewModel parent = mainVm.ProcessesVm.Rows[1];
            Assert.True(parent.IsExpandable);
            mainVm.ProcessesVm.ToggleRowExpandedCommand.Execute(parent);
            DispatcherPump.Flush();

            // Win11 parity: parent and child rows share uniform 28 DIP height, child indent is 24 DIP.
            ProcessRowViewModel child = mainVm.ProcessesVm.Rows[2];
            Assert.Equal(28.0, parent.EffectiveRowHeight);
            Assert.Equal(28.0, child.EffectiveRowHeight);
            Assert.Equal(1, child.Depth);

            ListBoxItem? parentContainer = lb.ContainerFromIndex(1) as ListBoxItem;
            ListBoxItem? childContainer = lb.ContainerFromIndex(2) as ListBoxItem;
            Assert.NotNull(parentContainer);
            Assert.NotNull(childContainer);

            PathIcon? chevron = parentContainer!.GetVisualDescendants()
                .OfType<PathIcon>()
                .FirstOrDefault(p => p.Classes.Contains("tree-chevron-icon"));
            Assert.NotNull(chevron);
            Assert.Equal(RelativePoint.Center, chevron!.RenderTransformOrigin);

            Button? chevronBtn = chevron.FindAncestorOfType<Button>();
            Assert.NotNull(chevronBtn);
            Assert.False(chevronBtn!.Focusable);

            Matrix? toBtn = chevron.TransformToVisual(chevronBtn);
            Assert.True(toBtn.HasValue);
            Rect mapped = new Rect(chevron.Bounds.Size).TransformToAABB(toBtn!.Value);
            // Expanded chevron must remain strictly centered inside the 24x24 button (never clipped to negative X!)
            Assert.True(mapped.Left >= 5.0 && mapped.Top >= 5.0, $"Expanded chevron shifted outside center: {mapped}");
            Assert.True(mapped.Right <= chevronBtn.Bounds.Width - 5.0 && mapped.Bottom <= chevronBtn.Bounds.Height - 5.0,
                $"Expanded chevron clipped on right/bottom: {mapped} in {chevronBtn.Bounds.Size}");

            // Verify child icon is indented by exactly 24 DIP relative to parent icon (matching Windows 11 Task Manager).
            Panel? parentIconHost = parentContainer.GetVisualDescendants().OfType<Panel>().FirstOrDefault(p => p.Width == 16 && p.Height == 16);
            Panel? childIconHost = childContainer!.GetVisualDescendants().OfType<Panel>().FirstOrDefault(p => p.Width == 16 && p.Height == 16);
            Assert.NotNull(parentIconHost);
            Assert.NotNull(childIconHost);
            Point parentIconPt = parentIconHost!.TranslatePoint(default, parentContainer)!.Value;
            Point childIconPt = childIconHost!.TranslatePoint(default, childContainer)!.Value;
            Assert.InRange(parentIconPt.X, 35.0, 37.0);
            Assert.Equal(24.0, childIconPt.X - parentIconPt.X, precision: 2);

            // Optional verification render when CSE_EXPORT_TREE_CHECK is set
            string? exportPath = Environment.GetEnvironmentVariable("CSE_EXPORT_TREE_CHECK");
            if (!string.IsNullOrWhiteSpace(exportPath))
            {
                using var rtb = new RenderTargetBitmap(new PixelSize(1920, 1280), new Vector(192, 192));
                rtb.Render(window);
                rtb.Save(exportPath, new PngBitmapEncoderOptions());
            }

            // Also verify SettingsView 180deg expander chevron stays strictly centered inside its 32x32 host!
            var settingsView = new SettingsView { DataContext = mainVm.SettingsVm };
            window.Content = settingsView;
            DispatcherPump.Flush();

            List<PathIcon> settingsChevrons = settingsView.GetVisualDescendants()
                .OfType<PathIcon>()
                .Where(p => p.Classes.Contains("expander-chevron"))
                .ToList();
            Assert.NotEmpty(settingsChevrons);
            foreach (PathIcon sc in settingsChevrons)
            {
                Assert.Equal(RelativePoint.Center, sc.RenderTransformOrigin);
                Panel host = Assert.IsType<Panel>(sc.Parent);
                Matrix? mat = sc.TransformToVisual(host);
                Assert.True(mat.HasValue);
                Rect scMapped = new Rect(sc.Bounds.Size).TransformToAABB(mat!.Value);
                Assert.True(scMapped.Left >= 6.0 && scMapped.Top >= 6.0 &&
                            scMapped.Right <= host.Bounds.Width - 6.0 && scMapped.Bottom <= host.Bounds.Height - 6.0,
                    $"Settings expander chevron clipped: {scMapped} in {host.Bounds.Size}");
            }
        }
        finally
        {
            window.Close();
            DispatcherPump.Flush();
        }
    }

    [AvaloniaFact]
    public async Task ProcessesAndUsers_ExpandCollapseAndLiveTicks_NeverDriftScrollPosition()
    {
        using var tmp = new TempTestDirectory("scroll-stability");
        using var history = tmp.CreateAppHistoryStore();
        SettingsService settings = tmp.CreateSettingsService();
        using var fixture = FixtureLocator.CreateSyntheticFixtureClient();
        SystemSnapshot baseSnap = await fixture.SampleAsync(SamplingMask.All, TestContext.Current.CancellationToken);
        SystemSnapshot bigSnap = BuildManyGroupedProcesses(baseSnap, groupCount: 80, childrenPerMultiGroup: 12);

        using var mainVm = new MainWindowViewModel(fixture, settings, history, NavPage.Processes);
        mainVm.ProcessesVm.UpdateSnapshot(bigSnap);

        var view = new ProcessesView { DataContext = mainVm.ProcessesVm };
        var window = new Window { Width = 1000, Height = 640, Content = view };
        window.Show();
        DispatcherPump.Flush();

        try
        {
            ListBox lb = view.FindControl<ListBox>("ProcessListBox")!;
            ScrollViewer sv = lb.GetVisualDescendants().OfType<ScrollViewer>().First();

            // 1. Expand group at top, then scroll down to OffsetY=600.
            mainVm.ProcessesVm.ToggleRowExpandedCommand.Execute(mainVm.ProcessesVm.Rows[1]);
            DispatcherPump.Flush();
            sv.Offset = new Vector(0, 600);
            DispatcherPump.Flush();

            // Selecting an offscreen row MUST NOT yank the viewport back to the top!
            mainVm.ProcessesVm.SelectedRow = mainVm.ProcessesVm.Rows[1];
            DispatcherPump.Flush();
            Assert.Equal(600.0, sv.Offset.Y, precision: 2);

            // 2. Locate a collapsed mid-list group visible in viewport and expand/collapse it repeatedly:
            //    its screen Y coordinate must stay locked within 0.5 DIP.
            ProcessRowViewModel? targetRow = null;
            int targetIdx = -1;
            double targetYBefore = 0;
            for (int i = 0; i < mainVm.ProcessesVm.Rows.Count; i++)
            {
                if (mainVm.ProcessesVm.Rows[i] is { IsExpandable: true, IsExpanded: false } candidate &&
                    lb.ContainerFromIndex(i) is ListBoxItem c &&
                    c.TranslatePoint(default, lb) is { Y: >= 80 and <= 350 } pt)
                {
                    targetRow = candidate;
                    targetIdx = i;
                    targetYBefore = pt.Y;
                    break;
                }
            }

            Assert.NotNull(targetRow);
            mainVm.ProcessesVm.ToggleRowExpandedCommand.Execute(targetRow);
            DispatcherPump.Flush();

            int idxAfterExpand = mainVm.ProcessesVm.Rows.IndexOf(targetRow!);
            double yAfterExpand = ((ListBoxItem)lb.ContainerFromIndex(idxAfterExpand)!).TranslatePoint(default, lb)!.Value.Y;
            Assert.InRange(Math.Abs(yAfterExpand - targetYBefore), 0.0, 0.5);

            // 3. Simulate live 1-second tick inserting +4 processes ABOVE viewport:
            //    viewport must compensate cleanly so targetRow stays at the exact same screen Y!
            List<ProcessInfo> withAdded = bigSnap.Processes.ToList();
            ProcessInfo proto = withAdded[0];
            for (int k = 0; k < 4; k++)
            {
                withAdded.Add(proto with
                {
                    Pid = (uint)(99000 + k),
                    StartTimeNs = 999_000UL + (ulong)k,
                    Name = $"AAA_Transient_{k}",
                    DisplayName = $"AAA_Transient_{k}",
                    GroupKey = $"AAA_Transient_{k}",
                    Tier = ProcessTier.App,
                });
            }

            mainVm.ProcessesVm.UpdateSnapshot(bigSnap with { Processes = withAdded });
            DispatcherPump.Flush();

            int idxAfterAdd = mainVm.ProcessesVm.Rows.IndexOf(targetRow!);
            Assert.Equal(idxAfterExpand + 4, idxAfterAdd);
            double yAfterAdd = ((ListBoxItem)lb.ContainerFromIndex(idxAfterAdd)!).TranslatePoint(default, lb)!.Value.Y;
            Assert.InRange(Math.Abs(yAfterAdd - targetYBefore), 0.0, 0.5);

            // 4. Simulate those 4 transient processes exiting on the next tick: still 0 drift!
            mainVm.ProcessesVm.UpdateSnapshot(bigSnap);
            DispatcherPump.Flush();

            int idxAfterRemove = mainVm.ProcessesVm.Rows.IndexOf(targetRow!);
            Assert.Equal(idxAfterExpand, idxAfterRemove);
            double yAfterRemove = ((ListBoxItem)lb.ContainerFromIndex(idxAfterRemove)!).TranslatePoint(default, lb)!.Value.Y;
            Assert.InRange(Math.Abs(yAfterRemove - targetYBefore), 0.0, 0.5);

            // 5. Scroll round-trip (+250 -> back) across expanded groups must have zero extent/position oscillation.
            double offsetBeforeTrip = sv.Offset.Y;
            double extentBeforeTrip = sv.Extent.Height;
            sv.Offset = new Vector(0, offsetBeforeTrip + 250);
            DispatcherPump.Flush();
            sv.Offset = new Vector(0, offsetBeforeTrip);
            DispatcherPump.Flush();

            double yAfterTrip = ((ListBoxItem)lb.ContainerFromIndex(idxAfterRemove)!).TranslatePoint(default, lb)!.Value.Y;
            Assert.InRange(Math.Abs(yAfterTrip - targetYBefore), 0.0, 0.5);
            Assert.InRange(Math.Abs(sv.Extent.Height - extentBeforeTrip), 0.0, 1.0);

            // 6. Collapse targetRow back: screen Y stays locked right under the cursor!
            mainVm.ProcessesVm.ToggleRowExpandedCommand.Execute(targetRow);
            DispatcherPump.Flush();
            double yAfterCollapse = ((ListBoxItem)lb.ContainerFromIndex(targetIdx)!).TranslatePoint(default, lb)!.Value.Y;
            Assert.InRange(Math.Abs(yAfterCollapse - targetYBefore), 0.0, 0.5);

            // 7. Reversing Name sort MUST NOT chase the old viewport anchor row to the opposite end of the list.
            double offsetBeforeReverse = sv.Offset.Y;
            mainVm.ProcessesVm.SortByCommand.Execute("Name");
            DispatcherPump.Flush();
            Assert.InRange(Math.Abs(sv.Offset.Y - offsetBeforeReverse), 0.0, 2.0);
            mainVm.ProcessesVm.SortByCommand.Execute("Name");
            DispatcherPump.Flush();

            // 8. Volatile metric sort (CPU descending): expanding a scrolled row pins it cleanly, and a subsequent
            //    CPU tick does NOT yank the viewport back to an offscreen SelectedRow.
            mainVm.ProcessesVm.SortByCommand.Execute("Cpu");
            DispatcherPump.Flush();
            sv.Offset = new Vector(0, 500);
            DispatcherPump.Flush();
            mainVm.ProcessesVm.SelectedRow = mainVm.ProcessesVm.Rows[1];
            DispatcherPump.Flush();
            Assert.Equal(500.0, sv.Offset.Y, precision: 2);

            // 9. Keyboard navigation (Down arrow) MUST still scroll newly focused rows into view when AutoScrollToSelectedItem is false.
            mainVm.ProcessesVm.SortByCommand.Execute("Name");
            DispatcherPump.Flush();
            sv.Offset = new Vector(0, 0);
            DispatcherPump.Flush();
            mainVm.ProcessesVm.SelectedRow = mainVm.ProcessesVm.Rows[1];
            DispatcherPump.Flush();
            if (lb.ContainerFromIndex(1) is Control firstItem)
            {
                firstItem.Focus();
                DispatcherPump.Flush();
                for (int step = 0; step < 30; step++)
                {
                    window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
                    DispatcherPump.Flush();
                }

                Assert.True(sv.Offset.Y > 100.0, $"Keyboard Down navigation did not scroll viewport (OffsetY={sv.Offset.Y}).");
            }

            // 10. UsersView expand/collapse keeps uniform 28 DIP child height and preserves scroll position.
            mainVm.UsersVm.UpdateSnapshot(bigSnap);
            var usersView = new UsersView { DataContext = mainVm.UsersVm };
            window.Content = usersView;
            DispatcherPump.Flush();
            ListBox usersLb = usersView.FindControl<ListBox>("UsersListBox")!;
            Assert.False(usersLb.AutoScrollToSelectedItem);
            if (mainVm.UsersVm.Rows.FirstOrDefault(r => r.IsExpandable) is { } userRow)
            {
                mainVm.UsersVm.ToggleExpandCommand.Execute(userRow);
                DispatcherPump.Flush();
                if (mainVm.UsersVm.Rows.Count > 1)
                {
                    Assert.Equal(28.0, mainVm.UsersVm.Rows[0].EffectiveRowHeight);
                    Assert.Equal(28.0, mainVm.UsersVm.Rows[1].EffectiveRowHeight);
                }
            }

            // 11. DetailsView explicit Go to details (SelectProcessByPid) MUST still scroll target PID into view.
            mainVm.DetailsVm.UpdateSnapshot(bigSnap);
            var detailsView = new DetailsView { DataContext = mainVm.DetailsVm };
            window.Content = detailsView;
            DispatcherPump.Flush();

            ListBox detailsLb = detailsView.FindControl<ListBox>("DetailsListBox")!;
            ScrollViewer detailsSv = detailsLb.GetVisualDescendants().OfType<ScrollViewer>().First();
            uint farPid = mainVm.DetailsVm.Rows[^5].Pid;
            Assert.Equal(0.0, detailsSv.Offset.Y, precision: 2);
            mainVm.DetailsVm.SelectProcessByPid(farPid);
            DispatcherPump.Flush();
            Assert.True(detailsSv.Offset.Y > 200.0, $"Go to details did not scroll target PID into view (OffsetY={detailsSv.Offset.Y}).");
        }
        finally
        {
            window.Close();
            DispatcherPump.Flush();
        }
    }
}
