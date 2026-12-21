using System.Windows.Controls;

namespace SyncBox.Controls
{
    /// <summary>
    /// The LED ring drawn as it really is: a strip mounted around a monitor, four edges with
    /// the same clockwise order the firmware uses. Every cell is a button, so one LED can be
    /// lit by hand while nothing is streaming.
    /// </summary>
    public partial class LedMonitorPreview : UserControl
    {
        public LedMonitorPreview()
        {
            InitializeComponent();
        }
    }
}
