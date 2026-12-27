using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Arise_RTM
{
    /// <summary>
    /// "Adder All" tab: pick your Lua script, see what is in it, then run every stat call in one go.
    /// The script is read, never executed: only S / SB / G / GB / P calls and simple loops are understood.
    /// </summary>
    public sealed class AdderPanel : Panel
    {
        private static readonly string RememberFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "adder_last.txt");

        private readonly IToolHost host;
        private readonly TextBox pathBox;
        private readonly Label summary, notes, fileInfo;
        private readonly CheckBox intBox, boolBox, packedBoolBox, packedIntBox;
        private readonly TileButton runButton;
        private readonly CheckBox turboBox;
        private readonly TextBox preview;
        private LuaImportResult loaded;

        public AdderPanel(IToolHost host)
        {
            this.host = host;
            Text = "Adder All";

            Controls.Add(new Label
            {
                Text = "Load your Lua script and run every stat write in it with one button. The script is only read, not executed.",
                Location = new Point(14, 8), Size = new Size(956, 16), ForeColor = UiStyle.Muted
            });

            Section file = new Section { Text = "Script", Location = new Point(14, 30), Size = new Size(956, 84) };
            pathBox = new TextBox { Location = new Point(14, 30), Width = 690 };
            Theme.Cue(pathBox, "Path to the .lua / .txt script");
            file.Controls.Add(pathBox);
            TileButton browse = new TileButton { Text = "Browse...", Outline = true, Centered = true };
            browse.SetBounds(712, 28, 110, 26);
            browse.Click += (s, e) => Browse();
            file.Controls.Add(browse);
            TileButton reload = new TileButton { Text = "Load", Centered = true };
            reload.SetBounds(830, 28, 112, 26);
            reload.Click += (s, e) => LoadScript(pathBox.Text.Trim());
            file.Controls.Add(reload);
            fileInfo = new Label { Location = new Point(14, 58), Size = new Size(930, 16), ForeColor = UiStyle.Muted };
            file.Controls.Add(fileInfo);
            Controls.Add(file);

            Section what = new Section { Text = "What to run", Location = new Point(14, 122), Size = new Size(470, 214) };
            intBox = Check(what, "Integer stats", 14, 30);
            boolBox = Check(what, "Bool stats (awards, unlock flags)", 14, 58);
            packedBoolBox = Check(what, "Packed flags", 14, 86);
            packedIntBox = Check(what, "Packed integers", 14, 114);
            summary = new Label { Location = new Point(14, 146), Size = new Size(440, 60), ForeColor = Theme.Text, UseMnemonic = false };
            what.Controls.Add(summary);
            Controls.Add(what);

            Section run = new Section { Text = "Run", Location = new Point(500, 122), Size = new Size(470, 214) };
            runButton = new TileButton { Text = "RUN ALL", Primary = true, Centered = true, Enabled = false };
            runButton.SetBounds(14, 30, 440, 40);
            runButton.Click += async (s, e) => await RunAll();
            run.Controls.Add(runButton);
            turboBox = new FlatCheck { Text = "Turbo: batch writes (fast; ignored when Verify read-back is on)", Checked = true, Location = new Point(14, 78), Size = new Size(440, 22) };
            run.Controls.Add(turboBox);
            notes = new Label { Location = new Point(14, 106), Size = new Size(440, 100), ForeColor = UiStyle.Muted, UseMnemonic = false };
            run.Controls.Add(notes);
            Controls.Add(run);

            Section list = new Section { Text = "Preview (first 400 writes)", Location = new Point(14, 344), Size = new Size(956, 308) };
            preview = new TextBox
            {
                Location = new Point(8, 26), Size = new Size(940, 274), Multiline = true, ReadOnly = true,
                ScrollBars = ScrollBars.Vertical, Font = Theme.Mono, BackColor = Color.FromArgb(11, 11, 11),
                ForeColor = Color.FromArgb(190, 190, 190), BorderStyle = BorderStyle.FixedSingle
            };
            list.Controls.Add(preview);
            Controls.Add(list);

            try { if (File.Exists(RememberFile)) pathBox.Text = File.ReadAllText(RememberFile).Trim(); } catch { }
            Refresh2();
        }

        public void SetCharacter(int slot)
        {
            runButton.Enabled = slot >= 0 && loaded != null && Selected().Count > 0;
        }

        private CheckBox Check(Control parent, string text, int x, int y)
        {
            CheckBox box = new FlatCheck { Text = text, Checked = true, Location = new Point(x, y), Size = new Size(430, 22) };
            box.CheckedChanged += (s, e) => Refresh2();
            parent.Controls.Add(box);
            return box;
        }

        private void Browse()
        {
            using (OpenFileDialog d = new OpenFileDialog { Title = "Choose the Lua script", Filter = "Lua / text (*.lua;*.txt)|*.lua;*.txt|All files (*.*)|*.*" })
            {
                if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
                pathBox.Text = d.FileName;
                LoadScript(d.FileName);
            }
        }

        private void LoadScript(string path)
        {
            if (!File.Exists(path))
            {
                MessageBox.Show("File not found:\n" + path, "Adder All", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            try
            {
                FileInfo info = new FileInfo(path);
                if (info.Length > 8 * 1024 * 1024) { MessageBox.Show("The file is too large (8 MB at most).", "Adder All"); return; }
                loaded = LuaImport.Parse(File.ReadAllText(path, Encoding.UTF8));
                fileInfo.Text = $"{info.Name}  -  {info.Length / 1024:N0} KB";
                try { File.WriteAllText(RememberFile, path); } catch { }
                host.Log($"Adder All: loaded {info.Name}: {loaded.Entries.Count:N0} writes.");
            }
            catch (Exception ex)
            {
                MessageBox.Show("Cannot read the script: " + ex.Message, "Adder All", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            Refresh2();
        }

        private List<StatEntry> Selected()
        {
            if (loaded == null) return new List<StatEntry>();
            return loaded.Entries.Where(e =>
                (e.Kind == StatEntryKind.Int && intBox.Checked) ||
                (e.Kind == StatEntryKind.Bool && boolBox.Checked) ||
                (e.Kind == StatEntryKind.PackedBool && packedBoolBox.Checked) ||
                (e.Kind == StatEntryKind.PackedInt && packedIntBox.Checked)).ToList();
        }

        private void Refresh2()
        {
            if (loaded == null)
            {
                summary.Text = "No script loaded.";
                notes.Text = "Pick the script, choose a character in the toolbar, then press RUN ALL.";
                runButton.Enabled = false;
                return;
            }

            int Count(StatEntryKind k) => loaded.Entries.Count(e => e.Kind == k);
            intBox.Text = $"Integer stats ({Count(StatEntryKind.Int):N0})";
            boolBox.Text = $"Bool stats - awards, unlock flags ({Count(StatEntryKind.Bool):N0})";
            packedBoolBox.Text = $"Packed flags ({Count(StatEntryKind.PackedBool):N0})";
            packedIntBox.Text = $"Packed integers ({Count(StatEntryKind.PackedInt):N0})";

            List<StatEntry> sel = Selected();
            summary.Text = $"{sel.Count:N0} writes selected of {loaded.Entries.Count:N0}.\n" + (sel.Count > 0 ? StatList.Describe(sel).Split('\n')[0] : "");
            notes.Text = string.Join("\n\n", loaded.Notes.DefaultIfEmpty("Nothing was skipped.")) +
                         "\n\nThe toolbar options (Save after write, Verify read-back, Ask before applying) apply. Cancel stops the run; what is written stays written.";

            StringBuilder sb = new StringBuilder();
            foreach (StatEntry e in sel.Take(400))
                sb.AppendLine(Describe(e));
            if (sel.Count > 400) sb.AppendLine($"... and {sel.Count - 400:N0} more");
            preview.Text = sb.ToString();

            runButton.Enabled = host.Slot >= 0 && sel.Count > 0;
        }

        private static string Describe(StatEntry e)
        {
            switch (e.Kind)
            {
                case StatEntryKind.Int: return $"int    {e.Name}  {e.IntValue}";
                case StatEntryKind.Bool: return $"bool   {e.Name}  {e.BoolValue.ToString().ToLowerInvariant()}";
                case StatEntryKind.PackedBool: return $"pbool  {e.Index}  {e.BoolValue.ToString().ToLowerInvariant()}";
                case StatEntryKind.PackedInt: return $"pint   {e.Index}  {e.IntValue}";
                default: return e.Name;
            }
        }

        private async Task RunAll()
        {
            List<StatEntry> entries = Selected();
            if (entries.Count == 0) return;

            string details = $"{StatList.Describe(entries)}\n\nThe tool writes exactly what the script says, with no check on the values. " +
                             "A wrong list can damage your character or your account. Change session afterwards.";
            bool turbo = turboBox.Checked;
            await host.RunAsync($"Adder All ({entries.Count:N0} writes)", StatList.RequiredHandlers(entries), StatList.OptionalHandlers,
                ctx => turbo && !ctx.Verify ? StatList.RunTurbo(ctx, entries) : StatList.Run(ctx, entries), details);
        }
    }
}
