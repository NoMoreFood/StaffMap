using System.Windows.Controls;

namespace StaffMap
{
    /// <summary>
    /// Interaction logic for OrgLevelNested.xaml
    /// </summary>
    public partial class OrgLevelNested : UserControl
    {
        public OrgLevelNested(Orientation oOrientation)
        {
            InitializeComponent();
            oStack.Orientation = oOrientation;
            OrgLevel.NotesFooter = oNotes;
        }
    }
}
