using System.Windows.Controls;

namespace MadClean.App.Views;

public partial class CleanScheduleView : UserControl
{
    public CleanScheduleView()
    {
        InitializeComponent();
        Loaded += async (_, _) => { if (DataContext is MainViewModel model) await model.ShowCleanScheduleAsync(); };
    }
}
