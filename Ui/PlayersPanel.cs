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
    /// Players tab: lists the live session roster (including the local player) and copies the car a
    /// selected player is driving into one of the player's own saved garages.
    /// </summary>
    public sealed class PlayersPanel : Panel
    {
        private const int LeftX = 10;
        private const int LeftWidth = 700;
        private const int RightX = 718;
        private const int RightWidth = 266;
        private const string AutoSavedGarage = "Auto - match the selected garage";

        private readonly IToolHost host;
        private readonly List<GarageZone> zones = new List<GarageZone>();

        private ComboBox garageBox, savedBox, killerBox;
        private CheckBox showAllGaragesBox;
        private ListView playerList;
        private Label summaryLabel, savedInfo, actionInfo, details, forceInfo;
        private TileButton refreshButton, loadSavedButton, copyButton, copyMeButton, forceKillButton;

        private PlayerRoster roster;
        private PlayerKill kill;
        private GtaGarage garage;
        private List<SessionPlayer> players = new List<SessionPlayer>();
        private bool attached;
        private bool building;
        private bool garageTouched;
        private bool savedAutoLoading;

        private PlayerRoster Roster
        {
            get
            {
                if (roster == null)
                    roster = new PlayerRoster(host.Engine, host.Log);
                return roster;
            }
        }

        private GtaGarage Garage
        {
            get
            {
                if (garage == null)
                    garage = new GtaGarage(host.Engine, host.Log);
                return garage;
            }
        }

        private PlayerKill Kill
        {
            get
            {
                if (kill == null)
                    kill = new PlayerKill(host.Engine, host.Log);
                return kill;
            }
        }

        public PlayersPanel(IToolHost host)
        {
            this.host = host;
            Text = "Players";

            if (GarageCatalog.Zones.Count == 0)
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "garages.txt");
                GarageCatalog.Load(path);
            }
            zones.AddRange(GarageCatalog.Zones);

            BuildUi();
            PopulateGarageBox();
            RefreshSavedBox();
            UpdateButtons();
        }

        // ---- lifetime ------------------------------------------------------------------

        public void Attach(int pid)
        {
            attached = true;
            garage = null;
            roster = null;
            kill = null;
            garageTouched = false;
            savedAutoLoading = false;
            players.Clear();
            playerList.Items.Clear();
            killerBox.Items.Clear();
            details.Text = "Select a player to see their details.";
            forceInfo.Text = "Select a target player in the list, choose who should be credited with the kill, then press Force kill.";
            summaryLabel.Text = "Press Refresh players to read the live session.";
            savedBox.Items.Clear();
            savedBox.Items.Add(AutoSavedGarage);
            savedBox.SelectedIndex = 0;
            savedInfo.Text = "Loading the game's saved-garage list...";
            PopulateGarageBox();
            UpdateButtons();

            // The Players tab has its own saved-garage store (the Vehicles tab's store is a
            // different instance), so read it here too. Otherwise the garage list only ever
            // showed the interiors already detected in the world.
            _ = EnsureSavedGaragesAsync();
        }

        public void Detach()
        {
            attached = false;
            garage = null;
            roster = null;
            kill = null;
            savedAutoLoading = false;
            players.Clear();
            playerList.Items.Clear();
            killerBox.Items.Clear();
            summaryLabel.Text = "Not connected. Connect to GTAV, then press Refresh players.";
            details.Text = "Select a player to see their details.";
            forceInfo.Text = "Connect to GTAV to force one player to kill another.";
            savedBox.Items.Clear();
            savedBox.Items.Add(AutoSavedGarage);
            savedBox.SelectedIndex = 0;
            savedInfo.Text = "Saved garages: not connected. Connect to GTAV to list every garage from the game's saved-garage data.";
            UpdateButtons();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible && attached)
                _ = EnsureSavedGaragesAsync();
        }

        // ---- UI ------------------------------------------------------------------------

        private void BuildUi()
        {
            Section rosterSection = new Section
            {
                Text = "Session players",
                Location = new Point(LeftX, 8),
                Size = new Size(LeftWidth, 424)
            };

            summaryLabel = new Label
            {
                Location = new Point(12, 24), Size = new Size(520, 18),
                ForeColor = UiStyle.Muted, UseMnemonic = false
            };
            summaryLabel.Text = "Not connected. Connect to GTAV, then press Refresh players.";
            rosterSection.Controls.Add(summaryLabel);

            refreshButton = new TileButton { Text = "Refresh players", Outline = true, Centered = true };
            refreshButton.SetBounds(530, 22, 158, 24);
            refreshButton.Click += async (s, e) => await RefreshPlayersAsync();
            rosterSection.Controls.Add(refreshButton);

            playerList = new ListView
            {
                Location = new Point(8, 50), Size = new Size(684, 366), View = View.Details, FullRowSelect = true,
                MultiSelect = false, HideSelection = false, BorderStyle = BorderStyle.None,
                ShowItemToolTips = true,
                BackColor = Theme.Tile, ForeColor = Theme.Text, HeaderStyle = ColumnHeaderStyle.Nonclickable,
                Font = Theme.Body
            };
            playerList.Columns.Add("#", 34);
            playerList.Columns.Add("Player", 150);
            playerList.Columns.Add("You", 42);
            playerList.Columns.Add("Dist", 60);
            playerList.Columns.Add("Health", 100);
            playerList.Columns.Add("Vehicle", 296);
            playerList.SelectedIndexChanged += (s, e) => { UpdateDetails(); UpdateButtons(); };
            rosterSection.Controls.Add(playerList);
            Controls.Add(rosterSection);

            Section copySection = new Section
            {
                Text = "Copy car to garage",
                Location = new Point(RightX, 8),
                Size = new Size(RightWidth, 424)
            };

            Label intro = new Label
            {
                Location = new Point(12, 24), Size = new Size(242, 32),
                ForeColor = UiStyle.Muted, UseMnemonic = false,
                Text = "Select a player (or use Copy my car) and choose the garage that should receive the copy."
            };
            copySection.Controls.Add(intro);

            copySection.Controls.Add(Field("Garage", 12, 62));
            garageBox = new ComboBox
            {
                Location = new Point(12, 78), Size = new Size(242, 22),
                DropDownStyle = ComboBoxStyle.DropDownList,
                DropDownWidth = 460
            };
            garageBox.SelectedIndexChanged += (s, e) =>
            {
                if (building)
                    return;
                garageTouched = true;
                if (savedBox != null && savedBox.Items.Count > 0)
                    savedBox.SelectedIndex = 0;
                UpdateButtons();
            };
            copySection.Controls.Add(garageBox);

            showAllGaragesBox = new FlatCheck
            {
                Text = "Show all garage zones", Location = new Point(12, 104), Size = new Size(242, 22)
            };
            showAllGaragesBox.CheckedChanged += (s, e) => { if (!building) PopulateGarageBox(); };
            copySection.Controls.Add(showAllGaragesBox);

            copySection.Controls.Add(Field("Saved garage", 12, 132));
            savedBox = new ComboBox
            {
                Location = new Point(12, 148), Size = new Size(242, 22),
                DropDownStyle = ComboBoxStyle.DropDownList,
                DropDownWidth = 460
            };
            savedBox.Items.Add(AutoSavedGarage);
            savedBox.SelectedIndex = 0;
            copySection.Controls.Add(savedBox);

            loadSavedButton = new TileButton { Text = "Read saved garages", Centered = true };
            loadSavedButton.SetBounds(12, 176, 242, 24);
            loadSavedButton.Click += async (s, e) => await LoadSavedAsync();
            copySection.Controls.Add(loadSavedButton);

            savedInfo = new Label
            {
                Location = new Point(12, 206), Size = new Size(242, 38),
                ForeColor = UiStyle.Muted, UseMnemonic = false
            };
            savedInfo.Text = "Every garage in the game's saved-garage list appears here, including empty ones. " +
                             "Press Read saved garages (Copy reads them automatically).";
            copySection.Controls.Add(savedInfo);

            copyButton = new TileButton { Text = "Copy selected player's car", Primary = true, Centered = true };
            copyButton.SetBounds(12, 248, 242, 28);
            copyButton.Click += async (s, e) => await CopyCarAsync(false);
            copySection.Controls.Add(copyButton);

            copyMeButton = new TileButton { Text = "Copy my car", Centered = true };
            copyMeButton.SetBounds(12, 284, 242, 28);
            copyMeButton.Click += async (s, e) => await CopyCarAsync(true);
            copySection.Controls.Add(copyMeButton);

            actionInfo = new Label
            {
                Location = new Point(12, 318), Size = new Size(242, 92),
                ForeColor = UiStyle.Muted, UseMnemonic = false,
                Text = "The selected player's current car is read through the game's own vehicle natives, " +
                       "then a copy is created and stored in the chosen saved garage. The original car is " +
                       "not changed or removed."
            };
            copySection.Controls.Add(actionInfo);
            Controls.Add(copySection);

            Section detailsSection = new Section
            {
                Text = "Selected player",
                Location = new Point(LeftX, 440),
                Size = new Size(974, 218)
            };
            details = new Label
            {
                Location = new Point(14, 26), Size = new Size(552, 184),
                ForeColor = Theme.Text, UseMnemonic = false,
                Text = "Select a player to see their details."
            };
            detailsSection.Controls.Add(details);

            Label forceTitle = new Label
            {
                Location = new Point(584, 26), Size = new Size(376, 18),
                ForeColor = Theme.Text, UseMnemonic = false,
                Text = "Force another player to kill this player"
            };
            detailsSection.Controls.Add(forceTitle);

            killerBox = new ComboBox
            {
                Location = new Point(584, 46), Size = new Size(376, 22),
                DropDownStyle = ComboBoxStyle.DropDownList,
                DropDownWidth = 460
            };
            killerBox.SelectedIndexChanged += (s, e) => UpdateButtons();
            detailsSection.Controls.Add(killerBox);

            forceKillButton = new TileButton { Text = "Force kill selected player", Centered = true };
            forceKillButton.SetBounds(584, 74, 376, 28);
            forceKillButton.Click += async (s, e) => await ForceKillAsync();
            detailsSection.Controls.Add(forceKillButton);

            forceInfo = new Label
            {
                Location = new Point(584, 108), Size = new Size(376, 102),
                ForeColor = UiStyle.Muted, UseMnemonic = false,
                Text = "The chosen player is queued as the source of a real weapon-damage event " +
                       "against the selected player. The session only accepts that event from the " +
                       "attacker's own console, so another player can be credited only when the " +
                       "victim is you: this client then kills its own ped with that player as the " +
                       "instigator."
            };
            detailsSection.Controls.Add(forceInfo);

            Controls.Add(detailsSection);
        }

        private Label Field(string text, int x, int y)
        {
            return new Label { Text = text, Location = new Point(x, y), AutoSize = true, ForeColor = UiStyle.Muted };
        }

        private void PopulateGarageBox()
        {
            if (garageBox == null)
                return;

            GarageZone previous = garageBox.SelectedItem as GarageZone;
            string keep = previous != null ? previous.Key : null;

            building = true;
            try
            {
                garageBox.Items.Clear();

                // The game's own saved-garage list first: it is the complete list of every
                // garage the player owns, including empty ones. World interiors detected by
                // position are only a bonus and are appended after it.
                foreach (GarageZone propertyZone in SavedPropertyZones())
                {
                    if (!garageBox.Items.Cast<GarageZone>().Any(z =>
                            string.Equals(z.Key, propertyZone.Key, StringComparison.OrdinalIgnoreCase)))
                    {
                        garageBox.Items.Add(propertyZone);
                    }
                }

                foreach (GarageZone zone in VisibleZones())
                {
                    if (!garageBox.Items.Cast<GarageZone>().Any(z =>
                            string.Equals(z.Key, zone.Key, StringComparison.OrdinalIgnoreCase)))
                    {
                        garageBox.Items.Add(zone);
                    }
                }

                int index = IndexOfZone(keep);
                if (index < 0 && garageBox.Items.Count > 0)
                    index = 0;
                if (index >= 0)
                    garageBox.SelectedIndex = index;
            }
            finally
            {
                building = false;
            }

            UpdateButtons();
        }

        /// <summary>
        /// Only garages that were detected with cars are offered by default. When none have been
        /// detected yet in this run, every online garage is offered so the list is never empty.
        /// Single-player garages are omitted: the game stores online personal vehicles only.
        /// </summary>
        private IEnumerable<GarageZone> VisibleZones()
        {
            IEnumerable<GarageZone> source = zones.Where(zone =>
                zone != null && !zone.IsWorld &&
                !string.Equals(zone.Kind, "sp", StringComparison.OrdinalIgnoreCase));

            if (showAllGaragesBox == null || !showAllGaragesBox.Checked)
            {
                List<GarageZone> detected = source.Where(zone => GarageCatalog.IsDetected(zone.Key)).ToList();
                if (detected.Count > 0)
                    return detected;
            }

            return source;
        }

        /// <summary>
        /// Every garage from the game's saved-garage list, occupied garages first and named after
        /// their cars, so every garage the player owns can be chosen.
        /// </summary>
        private IEnumerable<GarageZone> SavedPropertyZones()
        {
            if (!Garage.Saved.MpsvReady)
                return Enumerable.Empty<GarageZone>();

            return Garage.Saved.GarageZones(true);
        }

        private int IndexOfZone(string key)
        {
            if (string.IsNullOrEmpty(key))
                return -1;

            for (int i = 0; i < garageBox.Items.Count; i++)
            {
                GarageZone zone = garageBox.Items[i] as GarageZone;
                if (zone != null && string.Equals(zone.Key, key, StringComparison.OrdinalIgnoreCase))
                    return i;
            }

            return -1;
        }

        // ---- roster --------------------------------------------------------------------

        private async Task RefreshPlayersAsync()
        {
            if (!attached)
            {
                host.Log("Players: connect to the game first.");
                return;
            }

            List<SessionPlayer> found = null;
            bool savedOk = false;
            await host.RunAsync("Read players", new string[0], new string[0], context =>
            {
                context.Tick(0, 2);
                found = Roster.Read();
                context.Tick(1, 2);

                // Read the garage list in the same pass: the Players tab's garage picker must
                // show every saved garage, not only the interiors detected in the world.
                savedOk = Garage.Saved.Ready || Garage.Saved.Locate();
                context.Tick(2, 2);

                return new OptionResult
                {
                    Written = found.Count,
                    Note = $"{found.Count} player(s) in the session" +
                           (savedOk ? ", saved garages read" : "")
                };
            }, null, changesStats: false, needsCharacter: false);

            if (found == null)
                return;

            players = found;
            PopulatePlayerList();
            if (savedOk)
            {
                RefreshSavedBox();
                PopulateGarageBox();
            }
            AutoSelectCurrentGarage();
        }

        private void PopulatePlayerList()
        {
            SessionPlayer previous = SelectedPlayer();

            playerList.BeginUpdate();
            try
            {
                playerList.Items.Clear();
                foreach (SessionPlayer player in players)
                {
                    ListViewItem item = new ListViewItem(player.IndexText);
                    item.SubItems.Add(string.IsNullOrWhiteSpace(player.Name) ? "-" : player.Name);
                    item.SubItems.Add(player.Local ? "yes" : "");
                    item.SubItems.Add(player.Local ? "-" : $"{player.Distance:0} m");
                    item.SubItems.Add(HealthText(player));
                    item.SubItems.Add(player.InVehicle
                        ? $"{player.VehicleTitle}" + (player.VehicleHash != 0 ? $"  0x{player.VehicleHash:X8}" : "")
                        : "on foot");
                    item.Tag = player;
                    playerList.Items.Add(item);
                }
            }
            finally
            {
                playerList.EndUpdate();
            }

            if (previous != null)
            {
                foreach (ListViewItem item in playerList.Items)
                {
                    SessionPlayer player = item.Tag as SessionPlayer;
                    if (player != null && player.Ped == previous.Ped)
                    {
                        item.Selected = true;
                        break;
                    }
                }
            }

            int inVehicle = players.Count(player => player.InVehicle);
            summaryLabel.Text = $"{players.Count} player(s) in the session - {inVehicle} in a vehicle.";

            PopulateKillerBox();
            UpdateDetails();
            UpdateButtons();
        }

        /// <summary>
        /// Fills the "killer" picker with the live roster. The previously chosen player is kept
        /// (matched by ped, not by row), and the local player is the default so the button also
        /// works as the familiar "kill this player as me" action.
        /// </summary>
        private void PopulateKillerBox()
        {
            if (killerBox == null)
                return;

            SessionPlayer previous = killerBox.SelectedItem as SessionPlayer;
            ulong keep = previous != null ? previous.Ped : 0;

            building = true;
            try
            {
                killerBox.Items.Clear();
                foreach (SessionPlayer player in players)
                    killerBox.Items.Add(player);

                int index = -1;
                if (keep != 0)
                {
                    for (int i = 0; i < killerBox.Items.Count; i++)
                    {
                        SessionPlayer player = killerBox.Items[i] as SessionPlayer;
                        if (player != null && player.Ped == keep)
                        {
                            index = i;
                            break;
                        }
                    }
                }

                if (index < 0)
                {
                    for (int i = 0; i < killerBox.Items.Count; i++)
                    {
                        SessionPlayer player = killerBox.Items[i] as SessionPlayer;
                        if (player != null && player.Local)
                        {
                            index = i;
                            break;
                        }
                    }
                }

                if (index < 0 && killerBox.Items.Count > 0)
                    index = 0;

                if (index >= 0)
                    killerBox.SelectedIndex = index;
            }
            finally
            {
                building = false;
            }
        }

        private SessionPlayer SelectedPlayer()
        {
            return playerList.SelectedItems.Count > 0
                ? playerList.SelectedItems[0].Tag as SessionPlayer
                : null;
        }

        private SessionPlayer LocalPlayer()
        {
            return players.FirstOrDefault(player => player.Local);
        }

        private void AutoSelectCurrentGarage()
        {
            if (garageTouched)
                return;

            SessionPlayer me = LocalPlayer();
            if (me == null)
                return;

            GarageZone current = GarageCatalog.ZoneAt(me.X, me.Y, me.Z);
            if (current == null || current.IsWorld)
                return;

            int index = IndexOfZone(current.Key);
            if (index < 0 || garageBox.SelectedIndex == index)
                return;

            building = true;
            try
            {
                garageBox.SelectedIndex = index;
            }
            finally
            {
                building = false;
            }

            host.Log($"Players: you are inside {current.Name}; it is selected as the copy target.");
        }

        private string HealthText(SessionPlayer player)
        {
            if (player.MaxHealth <= 0f)
                return "-";
            return $"{player.Health:0} / {player.MaxHealth:0}";
        }

        private void UpdateDetails()
        {
            if (details == null)
                return;

            SessionPlayer player = SelectedPlayer();
            if (player == null)
            {
                details.Text = players.Count == 0
                    ? "Press Refresh players to read the live session.\r\n" +
                      "The list includes you, so you can copy your own current car too."
                    : "Select a player to see their details.";
                return;
            }

            string vehicle = player.InVehicle
                ? $"{player.VehicleTitle}" +
                  (string.IsNullOrWhiteSpace(player.VehicleClass) ? "" : $"  [{player.VehicleClass}]") +
                  (player.VehicleHash != 0 ? $"  0x{player.VehicleHash:X8}" : "")
                : "on foot";

            details.Text =
                $"Player:      {player.Title}\r\n" +
                $"Session #:   {player.IndexText}\r\n" +
                $"Local:       {(player.Local ? "yes (this is you)" : "no")}\r\n" +
                $"Distance:    {(player.Local ? "-" : $"{player.Distance:0.0} m")}\r\n" +
                $"Health:      {HealthText(player)}\r\n" +
                $"Position:    {player.X:0.0}, {player.Y:0.0}, {player.Z:0.0}\r\n" +
                $"Ped:         0x{player.Ped:X}\r\n" +
                $"Player ptr:  {(player.PlayerPointer != 0 ? "0x" + player.PlayerPointer.ToString("X") : "-")}\r\n" +
                $"Vehicle:     {vehicle}\r\n" +
                $"Vehicle ptr: {(player.VehiclePointer != 0 ? "0x" + player.VehiclePointer.ToString("X") : "-")}";
        }

        private void UpdateButtons()
        {
            SessionPlayer selected = SelectedPlayer();
            SessionPlayer me = LocalPlayer();
            SessionPlayer killer = killerBox != null ? killerBox.SelectedItem as SessionPlayer : null;
            bool zone = garageBox != null && garageBox.SelectedItem is GarageZone;

            if (refreshButton != null)
                refreshButton.Enabled = attached;
            if (loadSavedButton != null)
                loadSavedButton.Enabled = attached;
            if (copyButton != null)
                copyButton.Enabled = attached && zone && selected != null && selected.InVehicle;
            if (copyMeButton != null)
                copyMeButton.Enabled = attached && zone && me != null && me.InVehicle;
            if (forceKillButton != null)
                forceKillButton.Enabled = attached && selected != null && killer != null && killer.Ped != selected.Ped;
        }

        // ---- force kill ----------------------------------------------------------------

        private async Task ForceKillAsync()
        {
            if (!attached)
            {
                host.Log("Players: connect to the game first.");
                return;
            }

            SessionPlayer target = SelectedPlayer();
            SessionPlayer killer = killerBox != null ? killerBox.SelectedItem as SessionPlayer : null;
            SessionPlayer local = LocalPlayer();

            if (target == null)
            {
                host.Log("Players: select the player who should die first.");
                return;
            }

            if (killer == null)
            {
                host.Log("Players: choose the player who should be credited with the kill.");
                return;
            }

            if (killer.Ped == target.Ped)
            {
                host.Log("Players: the killer and the target must be two different players.");
                return;
            }

            PlayerKill killTool = Kill;
            bool killed = false;
            string note = string.Empty;

            await host.RunAsync(
                $"Force {killer.Title} to kill {target.Title}",
                new string[0], new string[0],
                context =>
                {
                    context.Tick(0, 1);
                    killed = killTool.ForceKill(killer, target, local, out note);
                    context.Tick(1, 1);

                    return new OptionResult
                    {
                        Written = killed ? 1 : 0,
                        Note = note
                    };
                },
                target.Local && !killer.Local
                    ? $"Kill you and report the death as a kill by {killer.Title}?"
                    : !target.Local && !killer.Local
                        ? $"Try to credit {killer.Title} for killing {target.Title}? The victim's " +
                          "console only accepts a hit from the console that sent it, so this is " +
                          "expected to fail."
                        : $"Send a real damage event with {killer.Title} as its source? {target.Title} " +
                          "dies and the kill is credited to them.",
                changesStats: false, needsCharacter: false);
        }

        // ---- saved garages -------------------------------------------------------------

        private async Task LoadSavedAsync()
        {
            if (!attached)
            {
                host.Log("Players: connect to the game first.");
                return;
            }

            await ReadSavedGaragesAsync();
            RefreshSavedBox();
            PopulateGarageBox();
        }

        /// <summary>
        /// Reads the game's saved-garage list for this panel if it has not been read yet. The
        /// Players tab owns a separate store from the Vehicles tab, so without this the garage
        /// picker could only offer the interiors the tool had already seen in the world.
        /// </summary>
        private async Task EnsureSavedGaragesAsync()
        {
            if (!attached || savedAutoLoading || Garage.Saved.Ready)
                return;

            savedAutoLoading = true;
            try
            {
                bool ok = await ReadSavedGaragesAsync();
                if (ok)
                {
                    RefreshSavedBox();
                    PopulateGarageBox();
                }
                else
                {
                    savedInfo.Text = "Saved garages: " + (Garage.Saved.LastError ??
                                     "not read yet. Press Read saved garages, or just press Copy.");
                }
            }
            catch (Exception ex)
            {
                host.Log("Players: could not read the saved garages automatically: " + ex.Message);
            }
            finally
            {
                savedAutoLoading = false;
            }
        }

        private async Task<bool> ReadSavedGaragesAsync()
        {
            bool ok = false;
            await host.RunAsync("Read saved garages", new string[0], new string[0], context =>
            {
                context.Tick(0, 1);
                ok = Garage.Saved.Ready || Garage.Saved.Locate();
                context.Tick(1, 1);
                return new OptionResult
                {
                    Written = ok ? 1 : 0,
                    Note = ok ? Garage.Saved.Summary() : (Garage.Saved.LastError ?? "saved garages were not located")
                };
            }, null, changesStats: false, needsCharacter: false);

            return ok;
        }

        private void RefreshSavedBox()
        {
            if (savedBox == null)
                return;

            GarageProperty previous = savedBox.SelectedItem as GarageProperty;
            int keep = previous != null ? previous.Index : -1;

            building = true;
            try
            {
                savedBox.Items.Clear();
                savedBox.Items.Add(AutoSavedGarage);
                savedBox.SelectedIndex = 0;

                if (Garage.Saved.MpsvReady)
                {
                    // Every garage in the saved list, including full ones, so nothing the player
                    // owns is hidden. Occupied garages are listed first.
                    foreach (GarageProperty property in Garage.Saved.SnapshotProperties()
                                 .OrderByDescending(p => p.Used)
                                 .ThenBy(p => p.Index))
                    {
                        int index = savedBox.Items.Add(property);
                        if (property.Index == keep)
                            savedBox.SelectedIndex = index;
                    }

                    savedInfo.Text = "Saved garages: " + Garage.Saved.Summary();
                }
                else
                {
                    savedInfo.Text = "Saved garages not read yet. Press Read saved garages, or just press Copy " +
                                     "(it reads them automatically).";
                }
            }
            finally
            {
                building = false;
            }
        }

        // ---- copy ----------------------------------------------------------------------

        private async Task CopyCarAsync(bool mine)
        {
            SessionPlayer player = mine ? LocalPlayer() : SelectedPlayer();
            if (player == null)
            {
                host.Log(mine
                    ? "Players: the local player is not in the roster yet. Press Refresh players."
                    : "Players: select a player in the list first.");
                return;
            }

            if (!player.InVehicle || player.VehiclePointer == 0 || player.VehicleHash == 0)
            {
                host.Log($"Players: {player.Title} is on foot, so there is no car to copy.");
                return;
            }

            GarageZone zone = garageBox.SelectedItem as GarageZone;
            if (zone == null)
            {
                host.Log("Players: choose the garage that should receive the copy.");
                return;
            }

            GarageProperty explicitTarget = savedBox.SelectedItem as GarageProperty;
            SessionPlayer source = player;
            GarageZone targetZone = zone;
            // An explicitly chosen saved garage wins; otherwise a "saved garage" entry in the
            // garage list already names the property. Both spawn the copy next to the player,
            // because their interior positions are not known.
            GarageZone spawnZone = explicitTarget != null
                ? (GarageZone.ForProperty(explicitTarget) ?? targetZone)
                : targetZone;
            string destination = explicitTarget != null ? explicitTarget.Name : targetZone.Name;
            List<string> required = VehicleNatives.Read.Concat(VehicleNatives.Spawn).Distinct().ToList();

            await host.RunAsync(
                $"Copy {source.VehicleTitle} from {source.Title} into {destination}",
                required, VehicleNatives.All,
                context =>
                {
                    if (!Garage.Saved.Ready && !Garage.Saved.Locate())
                        throw new InvalidOperationException(
                            "the saved garages could not be read: " + (Garage.Saved.LastError ?? "not located"));

                    if (!Garage.Saved.GarageVerified)
                        throw new InvalidOperationException(
                            "the garage-slot array is not confirmed on this session, so nothing was written. " +
                            "Press Read garage in the Vehicles tab and try again.");

                    GarageProperty target = null;
                    if (explicitTarget != null)
                        target = Garage.Saved.PropertyByIndex(explicitTarget.Index) ?? explicitTarget;
                    else if (targetZone.IsProperty)
                        target = Garage.Saved.PropertyByIndex(targetZone.PropertyIndex);
                    else
                        target = Garage.Saved.PropertyForZone(targetZone.Name, targetZone.Key, targetZone.Capacity, null);

                    if (target == null)
                        throw new InvalidOperationException(
                            $"no saved garage matched '{targetZone.Name}'. Pick the garage in the Saved list first " +
                            "(press Read saved garages), then copy again.");

                    if (target.Free <= 0)
                        throw new InvalidOperationException($"{target.Name} has no free slot.");

                    VehicleEntity from = new VehicleEntity
                    {
                        Address = host.Engine.IsPs5 ? 0UL : source.VehiclePointer,
                        Handle = host.Engine.IsPs5 ? unchecked((int)(uint)source.VehiclePointer) : 0,
                        ModelHash = source.VehicleHash,
                        Model = source.VehicleModel,
                        Display = source.VehicleDisplay,
                        ClassName = source.VehicleClass
                    };

                    VehicleSettings settings = Garage.ReadSettings(from, context);
                    uint modelHash = settings != null ? settings.ModelHash : 0;
                    if (modelHash == 0)
                        modelHash = source.VehicleHash;
                    if (modelHash == 0)
                        throw new InvalidOperationException("the car's model could not be read.");

                    settings.ModelHash = modelHash;
                    if (string.IsNullOrWhiteSpace(settings.Model))
                        settings.Model = source.VehicleModel;

                    OptionResult result = new OptionResult();
                    VehicleEntity created = Garage.Create(modelHash, settings, spawnZone, 0, context, result, null, target);
                    if (created == null)
                    {
                        if (string.IsNullOrWhiteSpace(result.Note))
                            result.Note = "the vehicle could not be created";
                        return result;
                    }

                    if (Garage.LastCreateStored)
                    {
                        result.Note = $"copied {source.VehicleTitle} from {source.Title} into {targetZone.Name}";
                        host.Log("Players: " + result.Note + " (" + Garage.LastStorageNote + ").");
                    }
                    else
                    {
                        result.Written = Math.Max(1, result.Written);
                        result.Note = $"created {source.VehicleTitle} in {targetZone.Name}, but it was not stored in " +
                                      $"the saved garage: {Garage.LastStorageNote ?? "unknown reason"}";
                        host.Log("Players: " + result.Note + ".");
                    }

                    return result;
                },
                $"Copy {source.VehicleTitle} from {source.Title} into {targetZone.Name}?",
                changesStats: false, needsCharacter: false);

            RefreshSavedBox();
            PopulateGarageBox();
        }
    }
}
