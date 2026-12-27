using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Arise_RTM
{
    /// <summary>
    /// "Outfit Loader" tab: pick a folder, every .txt outfit in it is read (outfit 1 to 20, or the slot written in the file)
    /// and can be written to the game's outfit slots in one go.
    /// </summary>
    public sealed class OutfitLoaderPanel : Panel
    {
        private static readonly string RememberFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "outfit_folder.txt");

        private readonly IToolHost host;
        private readonly OutfitsPanel mainPanel;
        private readonly GTAOutfits outfits;
        private readonly TextBox folderBox;
        private readonly ListView list;
        private readonly Label status;
        private readonly TileButton applyAll, applySelected;
        private List<FolderOutfit> items = new List<FolderOutfit>();
        private bool attached;

        public OutfitLoaderPanel(IToolHost host, OutfitsPanel mainPanel)
        {
            this.host = host;
            this.mainPanel = mainPanel;
            outfits = new GTAOutfits(host.Connection);
            Text = "Outfit Loader";

            Controls.Add(new Label
            {
                Text = "Auto list loader: every .txt in the folder becomes an outfit. Files are taken in name order (outfit 1 to 20) unless they contain a slot line.",
                Location = new Point(14, 8), Size = new Size(956, 16), ForeColor = UiStyle.Muted
            });

            Section folder = new Section { Text = "Folder", Location = new Point(14, 30), Size = new Size(956, 64) };
            folderBox = new TextBox { Location = new Point(14, 30), Width = 690 };
            Theme.Cue(folderBox, @"e.g. C:\Users\rj\Downloads\Funcult");
            folder.Controls.Add(folderBox);
            TileButton browse = new TileButton { Text = "Pick folder...", Outline = true, Centered = true };
            browse.SetBounds(712, 28, 110, 26);
            browse.Click += (s, e) => Browse();
            folder.Controls.Add(browse);
            TileButton reload = new TileButton { Text = "Reload", Centered = true };
            reload.SetBounds(830, 28, 112, 26);
            reload.Click += (s, e) => LoadFolder(folderBox.Text.Trim());
            folder.Controls.Add(reload);
            Controls.Add(folder);

            Section outfitsSection = new Section { Text = "Outfits found", Location = new Point(14, 102), Size = new Size(956, 480) };
            list = new ListView
            {
                Location = new Point(8, 26), Size = new Size(940, 446), View = View.Details, FullRowSelect = true, MultiSelect = true,
                HideSelection = false, BorderStyle = BorderStyle.None, BackColor = Theme.Tile, ForeColor = Theme.Text,
                HeaderStyle = ColumnHeaderStyle.Nonclickable, Font = Theme.Body
            };
            list.Columns.Add("Slot", 50);
            list.Columns.Add("Name", 230);
            list.Columns.Add("File", 230);
            list.Columns.Add("Parts", 60);
            list.Columns.Add("Check", 350);
            outfitsSection.Controls.Add(list);
            Controls.Add(outfitsSection);

            applySelected = new TileButton { Text = "Apply selected", Outline = true, Centered = true, Enabled = false };
            applySelected.SetBounds(14, 592, 200, 30);
            applySelected.Click += async (s, e) => await Apply(true);
            applyAll = new TileButton { Text = "APPLY ALL TO SLOTS", Primary = true, Centered = true, Enabled = false };
            applyAll.SetBounds(224, 592, 260, 30);
            applyAll.Click += async (s, e) => await Apply(false);
            status = new Label { Location = new Point(496, 598), Size = new Size(474, 36), ForeColor = UiStyle.Muted, UseMnemonic = false };
            Controls.AddRange(new Control[] { applySelected, applyAll, status });

            Controls.Add(new Label
            {
                Text = "Needs the game connected. Writes the outfits of the character loaded in the game. Names are limited to 31 bytes.",
                Location = new Point(14, 634), Size = new Size(956, 16), ForeColor = UiStyle.Muted
            });

            list.SelectedIndexChanged += (s, e) => UpdateButtons();
            try { if (File.Exists(RememberFile)) folderBox.Text = File.ReadAllText(RememberFile).Trim(); } catch { }
        }

        public void Attach(int pid)
        {
            outfits.SetProcess(pid);
            attached = true;
            UpdateButtons();
        }

        public void Detach()
        {
            outfits.SetProcess(-1);
            attached = false;
            UpdateButtons();
        }

        private void Browse()
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog { Description = "Folder with the outfit .txt files", SelectedPath = folderBox.Text })
            {
                if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
                folderBox.Text = d.SelectedPath;
                LoadFolder(d.SelectedPath);
            }
        }

        private void LoadFolder(string path)
        {
            if (!Directory.Exists(path))
            {
                MessageBox.Show("Folder not found:\n" + path, "Outfit Loader", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            try { File.WriteAllText(RememberFile, path); } catch { }
            items = OutfitFolder.Load(path);

            list.BeginUpdate();
            list.Items.Clear();
            foreach (FolderOutfit o in items)
            {
                ListViewItem row = new ListViewItem(o.Problem == null ? o.Slot.ToString() : "-");
                row.SubItems.Add(o.Outfit?.Name ?? "(no name)");
                row.SubItems.Add(o.File);
                row.SubItems.Add(o.Outfit != null ? o.Outfit.Parts.Count.ToString() : "0");
                bool tooLong = o.Outfit?.Name != null && System.Text.Encoding.UTF8.GetByteCount(o.Outfit.Name) > 31;
                if (o.Problem == null && tooLong) o.Problem = "name is longer than 31 bytes";
                row.SubItems.Add(o.Problem ?? "OK");
                row.ForeColor = o.Problem == null ? Theme.Text : Theme.Bad;
                row.Tag = o;
                list.Items.Add(row);
            }
            list.EndUpdate();

            int ok = items.Count(o => o.Problem == null);
            status.Text = $"{items.Count} file(s), {ok} ready, {items.Count - ok} with problems.";
            host.Log($"Outfit Loader: {ok}/{items.Count} outfits ready from {path}.");
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            bool ready = attached && items.Any(o => o.Problem == null);
            applyAll.Enabled = ready;
            applySelected.Enabled = ready && list.SelectedItems.Count > 0;
        }

        private async Task Apply(bool selectedOnly)
        {
            List<FolderOutfit> todo = selectedOnly
                ? list.SelectedItems.Cast<ListViewItem>().Select(i => (FolderOutfit)i.Tag).Where(o => o.Problem == null).ToList()
                : items.Where(o => o.Problem == null).ToList();
            if (todo.Count == 0) return;

            string slots = string.Join(", ", todo.Select(o => o.Slot));
            if (!host.Confirm($"Overwrite {todo.Count} outfit slot(s) ({slots}) with the loaded outfits?", "Outfit Loader"))
                return;

            applyAll.Enabled = applySelected.Enabled = false;
            int done = 0;
            string error = null;
            await Task.Run(() =>
            {
                try
                {
                    foreach (FolderOutfit o in todo)
                    {
                        int index = o.Slot - 1;
                        if (o.Outfit.Name != null) outfits.WriteName(index, o.Outfit.Name);
                        outfits.WriteComponents(index, OutfitImport.ApplyTo(o.Outfit, outfits.ReadComponents(index)));
                        done++;
                    }
                }
                catch (Exception ex) { error = ex.Message; }
            });

            host.Log($"Outfit Loader: {done}/{todo.Count} slot(s) written" + (error != null ? ", error: " + error : "."));
            status.Text = error == null ? $"{done} outfit(s) written." : $"Stopped after {done}: {error}";
            host.SetStatus(error == null ? $"{done} outfits loaded" : "Outfit load failed", error == null ? Theme.Ok : Theme.Bad);
            try { host.Connection.Notify($"Arise - RTM: {done} outfits loaded"); } catch { }
            mainPanel.RefreshOutfits();
            UpdateButtons();
        }
    }
}
