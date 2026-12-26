using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using static DesktopWidget.Checks;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    internal async Task TestMenus()
    {
        foreach(var theme in Palettes.Keys)
        {
            Pref.Theme=theme;
            Width=theme=="navy"?820:280;
            Height=440;
            Theme();
            Pref.Modules=["calculator"];
            active="calculator";
            convertMode=true;
            RenderShell();
            ShowPage();
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            var menus=All<ComboBox>(current!).ToArray();
            Assert(menus.Length==3,"converter selectors");
            foreach(var combo in menus)
            {
                combo.IsDropDownOpen=true;
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                var popup=(Popup)combo.Template.FindName("PART_Popup",combo);
                Assert(popup.IsOpen && popup.Child is Border {CornerRadius.TopLeft:11} menu &&
                    menu.ActualWidth>=combo.ActualWidth-1 && menu.Background==B("Back"),"themed popup "+theme);
                var item=(ComboBoxItem)combo.ItemContainerGenerator.ContainerFromIndex(combo.SelectedIndex);
                Assert(item.Template.FindName("Mark",item) is System.Windows.Shapes.Path {Opacity:1},"selection");
                combo.IsDropDownOpen=false;
            }
        }
        OpenSettings();
        await Task.Delay(350);
        foreach(var c in All<ComboBox>(current!).ToArray())
        {
            c.IsDropDownOpen=true;
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            Assert(c.Template.FindName("Menu",c) is Border { ActualHeight:>20 },"profile and filters");
            c.IsDropDownOpen=false;
        }
    }
}
