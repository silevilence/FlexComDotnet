using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using FlexComDotnet.Core.Features.Checksum.Services;
using FlexComDotnet.Core.Features.ProcessMonitor.Models;
using FlexComDotnet.Core.Features.ProcessMonitor.Services;
using FlexComDotnet.Core.Features.ProcessMonitor.ViewModels;
using FlexComDotnet.Core.Features.Protocol.Services;
using FlexComDotnet.Core.Features.Serial.Models;
using FlexComDotnet.Core.Features.Serial.Services;
using FlexComDotnet.Features.ProcessMonitor.Views;
using FlexComDotnet.Tests.Features.Layout;
using FluentAssertions;
using Moq;

namespace FlexComDotnet.Tests.Features.ProcessMonitor;

public class ProcessPickerTests
{
    [Fact]
    public void TypingInDropdown_ShouldFilterTheLastRefreshAndOnlySelectExistingRows() => DockWorkspaceTests.RunSta(() =>
    {
        var store = new Mock<IConfigurationService>();
        store.Setup(c => c.Load()).Returns(new AppConfig());
        var session = new ProcessMonitorSession(Mock.Of<IProcessMonitorTransport>());
        try
        {
            var vm = new ProcessMonitorViewModel(store.Object, session, new(), new ProtocolParserService(new ChecksumService()));
            var first = new ProcessMonitorTarget(1234, 1, "SerialTool", "x64");
            var second = new ProcessMonitorTarget(5234, 2, "Other", "x86");
            vm.Processes = [first, second];
            var view = new ProcessMonitorView { DataContext = vm };
            using var host = new HwndSource(new HwndSourceParameters("Process picker test", 900, 600)
            {
                WindowStyle = 0, PositionX = -10000, PositionY = -10000
            }) { RootVisual = view };
            view.Measure(new Size(900, 600));
            view.Arrange(new Rect(0, 0, 900, 600));
            var picker = view.FindName("ProcessPicker").Should().BeOfType<ComboBox>().Subject;
            picker.ApplyTemplate();
            picker.IsDropDownOpen = true;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var search = picker.Template.FindName("ProcessSearch", picker).Should().BeOfType<TextBox>().Subject;
            picker.IsDropDownOpen.Should().BeTrue();
            search.IsKeyboardFocused.Should().BeTrue();
            void Type(string query)
            {
                search.SelectAll();
                search.SelectedText = query;
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
                picker.IsDropDownOpen.Should().BeTrue($"editing '{query}' should keep the search box open");
            }

            Type("rIaL");
            picker.Items.Cast<object>().Should().Equal(first);
            void Press(Key key) => search.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(search), 0, key)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Press(Key.Enter);
            vm.SelectedTarget.Should().Be(first);
            picker.IsDropDownOpen.Should().BeFalse();
            picker.IsDropDownOpen = true;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Type("523");
            picker.Items.Cast<object>().Should().Equal(second);
            vm.SelectedTarget.Should().BeNull();
            Type("missing");
            picker.Items.Count.Should().Be(0);
            Type("");
            picker.Items.Cast<object>().Should().Equal(first, second);
            Type("234");
            vm.Processes = [second];
            picker.Items.Cast<object>().Should().Equal(second);
            picker.IsDropDownOpen.Should().BeTrue();
            Press(Key.Enter);
            vm.SelectedTarget.Should().Be(second);
            picker.IsDropDownOpen.Should().BeFalse();
            picker.IsDropDownOpen = true;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            search.Text.Should().BeEmpty();
            Press(Key.Down);
            ((ComboBoxItem)picker.ItemContainerGenerator.ContainerFromIndex(0)).IsKeyboardFocused.Should().BeTrue();
            search.Focus();
            Press(Key.Escape);
            picker.IsDropDownOpen.Should().BeFalse();
        }
        finally { session.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    });
}
