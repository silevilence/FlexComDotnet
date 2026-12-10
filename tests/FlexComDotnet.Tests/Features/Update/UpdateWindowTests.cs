using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using FlexComDotnet.Core.Features.Update.Models;
using FlexComDotnet.Core.Features.Update.Services;
using FlexComDotnet.Core.Features.Update.ViewModels;
using FlexComDotnet.Features.Update.Views;
using FlexComDotnet.Tests.Features.Layout;
using FluentAssertions;
using Moq;

namespace FlexComDotnet.Tests.Features.Update;

public class UpdateWindowTests
{
    [Fact]
    public void ReleaseNotes_ShouldRenderHeadingsListsEmphasisAndQuotes() => DockWorkspaceTests.RunSta(() =>
    {
        var (window, model) = CreateWindow();
        model.ReleaseNotes = "## 新功能\n\n- 支持 **配置** 和 `USB`\n\n> [查看详情](https://example.org/notes)";
        Layout(window);
        var viewer = window.FindName("ReleaseNotesViewer").Should().BeOfType<FlowDocumentScrollViewer>().Subject;
        var document = viewer.Document;
        var heading = document.Blocks.FirstBlock.Should().BeOfType<Paragraph>().Subject;
        heading.FontSize.Should().BeGreaterThan(document.FontSize);
        var list = heading.NextBlock.Should().BeOfType<List>().Subject;
        var paragraph = (Paragraph)list.ListItems.FirstListItem.Blocks.FirstBlock;
        paragraph.Inlines.OfType<Bold>().Should().ContainSingle();
        var quote = list.NextBlock.Should().BeOfType<Section>().Subject;
        ((Paragraph)quote.Blocks.FirstBlock).Inlines.OfType<Hyperlink>().Single().NavigateUri
            .Should().Be(new Uri("https://example.org/notes"));
        new TextRange(document.ContentStart, document.ContentEnd).Text.Should().Contain("USB").And.NotContain("**");

        model.ReleaseNotes = "";
        Layout(window);
        viewer.Document.Blocks.Should().BeEmpty();
    });

    [Fact]
    public void Downloading_ShouldPreserveNotesHeightAndShowProgress() => DockWorkspaceTests.RunSta(() =>
    {
        var (window, model) = CreateWindow();
        model.ReleaseNotes = string.Concat(Enumerable.Repeat("- 更新内容\n", 60));
        Layout(window);
        var viewer = window.FindName("ReleaseNotesViewer").Should().BeOfType<FlowDocumentScrollViewer>().Subject;
        var height = viewer.ActualHeight;
        height.Should().BeGreaterThan(160);
        model.IsDownloading = true;
        model.DownloadProgress = 42;
        model.DownloadProgressText = "42.0 MB / 100.0 MB";
        model.DownloadSpeedText = "1.2 MB/s";
        Layout(window);
        var progress = window.FindName("DownloadProgressBar").Should().BeOfType<ProgressBar>().Subject;
        progress.ActualWidth.Should().BeGreaterThan(0);
        progress.Value.Should().Be(42);
        viewer.ActualHeight.Should().BeApproximately(height, 1);
    });

    private static (UpdateWindow, UpdateViewModel) CreateWindow()
    {
        var service = new Mock<IUpdateService>();
        service.SetupGet(s => s.CurrentVersion).Returns(VersionInfo.Parse("1.0.0"));
        var model = new UpdateViewModel(service.Object) { HasUpdate = true, LatestVersion = "1.1.0" };
        return (new UpdateWindow(model), model);
    }

    private static void Layout(Window window)
    {
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
        var content = (FrameworkElement)window.Content;
        var size = new Size(window.MinWidth - 16, window.MinHeight - 40);
        content.Measure(size);
        content.Arrange(new Rect(size));
        content.UpdateLayout();
    }
}
