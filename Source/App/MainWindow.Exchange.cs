using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace StaffMap
{
    public partial class MainWindow
    {
        private async void ImportCsv_Click(object sender, RoutedEventArgs e)
        {
            if (bBusy) return;
            string path = PromptOpenFile("Import CSV", "CSV Files (*.csv)|*.csv");
            if (path != null) await ImportCsvAsync(path);
        }

        internal async Task<bool> ImportCsvAsync(string path, Func<OrganizationDocument, bool> review = null)
        {
            if (bBusy) return false;
            SetBusy(true, "Validating CSV...");
            try
            {
                var (document, snapshot) = await Task.Run(() =>
                {
                    var imported = OrganizationCsv.Read(path);
                    return (imported, OrganizationFile.Serialize(imported));
                });
                SetBusy(false);
                bool accepted = review != null ? review(document) : ReviewCsv(document);
                if (!accepted || !await CanReplaceDocumentAsync()) return false;
                SetBusy(true, "Importing CSV...");
                var chart = await Task.Run(() => document.ToChart());
                await SetDocumentAsync(document, null, chart, "CSV imported. Save the project to keep your work.",
                    snapshot);
                RememberImport(new RecentImport { CsvPath = Path.GetFullPath(path) });
                return true;
            }
            catch (Exception exception)
            {
                Trace.WriteLine(exception);
                oStatusText.Text = "CSV import failed. " + exception.Message;
                oStatusText.ToolTip = exception.Message;
                return false;
            }
            finally { SetBusy(false); }
        }

        private bool ReviewCsv(OrganizationDocument document)
        {
            var rules = DisplayNameRules.LoadText();
            int filled = document.Positions.Count(item => item.PersonId.HasValue);
            string description =
                $"{rules.Format("Department", document.Name)}: {document.Departments.Count:N0} containers, " +
                $"{filled:N0} filled positions, {document.Positions.Count - filled:N0} vacancies. " +
                "Import opens a new project. You can save the current project first. " +
                "Use Export CSV for a template; separate relationship IDs with semicolons.";
            return new ExchangeReviewDialog("Import CSV", description, CsvPreview(document, rules),
                ExchangeReviewMode.Import) { Owner = this }.ShowDialog() == true;
        }

        internal static IEnumerable<OrganizationChange> CsvPreview(OrganizationDocument document, DisplayNameRules rules)
        {
            var people = document.People.ToDictionary(item => item.Id);
            var entries = document.Positions.ToDictionary(item => item.Id, item =>
            {
                string label = item.PersonId is Guid id ? rules.Format("DisplayName", people[id].Label) :
                    OrganizationPosition.VacantLabel(rules.Format("Title", item.Title));
                return (Label: label, Placements: new List<string>());
            });

            foreach (var department in document.Departments)
            {
                string name = rules.Format("Department", department.Name);
                if (department.Managers.Count > 0)
                {
                    string managerLabel = name + " (Manager)";
                    foreach (Guid id in department.Managers) entries[id].Placements.Add(managerLabel);
                }
                foreach (Guid id in department.Members) entries[id].Placements.Add(name);
                yield return new OrganizationChange { Change = "Container", Item = name,
                    After = $"{department.Managers.Count:N0} managers; {department.Members.Count:N0} members; " +
                        $"{department.Children.Count:N0} child containers" +
                        (department.Notes.Length == 0 ? "" : Environment.NewLine + department.NotesText) };
            }
            foreach (var position in document.Positions)
            {
                var person = position.PersonId is Guid occupant ? people[occupant] : null;
                var entry = entries[position.Id];
                yield return new OrganizationChange { Change = person == null ? "Vacancy" : "Filled Position",
                    Item = entry.Label, Before = string.Join("; ", entry.Placements),
                    After = string.Join(" · ", new[] { rules.Format("Title", position.Title),
                        rules.Format("Company", person?.Company), rules.Format("Site", person?.Site),
                        rules.Format("Office", person?.Location), rules.Format("Telephone", person?.Telephone),
                        rules.Format("Email", person?.Email),
                        position.ManagerPositionId is Guid manager ? "Reports To: " + entries[manager].Label : null,
                        position.SecondaryManagerPositionIds.Count > 0 ? "Dotted Line: " +
                            string.Join("; ", position.SecondaryManagerPositionIds.Select(id => entries[id].Label)) :
                            null }
                        .Where(value => !string.IsNullOrWhiteSpace(value))) };
            }
        }

        private async void ExportCsv_Click(object sender, RoutedEventArgs e)
        {
            if (bBusy || Document == null) return;
            string path = PromptSaveFile("Export CSV", "CSV Files (*.csv)|*.csv", ".csv");
            if (path == null) return;
            SetBusy(true, "Exporting CSV...");
            try
            {
                await Task.Run(() => OrganizationCsv.Write(path, Document));
                oStatusText.Text = "CSV exported. It includes the whole organization; save views in the project file.";
            }
            catch (Exception exception)
            {
                Trace.WriteLine(exception);
                oStatusText.Text = "CSV export failed. " + exception.Message;
            }
            finally { SetBusy(false); }
        }

        private async void CompareProject_Click(object sender, RoutedEventArgs e)
        {
            if (bBusy || Document == null) return;
            string path = PromptOpenFile("Compare With Saved Chart", "Staff Map Projects (*.staffmap)|*.staffmap");
            if (path == null) return;
            SetBusy(true, "Comparing organizations...");
            try
            {
                var changes = await Task.Run(() => OrganizationComparison.Compare(
                    OrganizationFile.Deserialize(OrganizationFile.ReadBytes(path)), Document));
                SetBusy(false);
                new ExchangeReviewDialog("Compare Charts", changes.Count == 0 ?
                    "No organization changes were found." :
                    $"{changes.Count:N0} changes from {Path.GetFileName(path)} to the current chart. " +
                    "This review does not change either project.", changes) { Owner = this }.ShowDialog();
                oStatusText.Text = $"Comparison complete: {changes.Count:N0} changes.";
            }
            catch (Exception exception)
            {
                Trace.WriteLine(exception);
                oStatusText.Text = "The charts could not be compared. " + exception.Message;
            }
            finally { SetBusy(false); }
        }
    }
}
