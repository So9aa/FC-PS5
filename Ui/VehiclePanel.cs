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
    /// Vehicle Editor tab: scans the live vehicle pool, groups what it finds by garage interior,
    /// and edits or creates vehicles with the game's own vehicle natives.
    /// </summary>
    public sealed class VehiclePanel : Panel
    {
        private const int LeftX = 10;
        private const int LeftWidth = 470;
        private const int RightX = 488;
        private const int RightWidth = 486;
        private const int Gap = 8;
        private const string AutoSavedGarage = "Auto - match the garage the car is in";

        private static readonly string[] WheelTypes =
        {
            "Sport", "Muscle", "Lowrider", "SUV", "Off-road", "Tuner", "Bike",
            "High-end", "Benny's", "Formula", "Street", "Cult"
        };

        private static readonly string[] WindowTints =
        {
            "None", "Black", "Dark smoke", "Light smoke", "Stock", "Clear", "Pure black"
        };

        private readonly IToolHost host;
        private readonly List<GarageZone> zones = new List<GarageZone>();
        private readonly GarageZone world = GarageZone.World();

        private ComboBox garageBox, modelBox, wheelTypeBox, windowTintBox, savedBox;
        private ListView vehicleList;
        private TextBox plateBox;
        private Label garageInfo, catalogInfo, actionInfo, savedInfo;
        private CheckBox showAllGaragesBox, writeModKitBox;

        private NumberBox primaryBox, secondaryBox, pearlBox, wheelColorBox, interiorBox, dashboardBox;
        private NumberBox customPrimaryRBox, customPrimaryGBox, customPrimaryBBox;
        private NumberBox customSecondaryRBox, customSecondaryGBox, customSecondaryBBox;
        private NumberBox smokeRBox, smokeGBox, smokeBBox;
        private NumberBox frontWheelBox, rearWheelBox, plateIndexBox, liveryBox, modKitBox, xenonColorBox;
        private NumberBox engineBox, brakesBox, transBox, suspBox, armorBox;

        private CheckBox customPrimaryBox, customSecondaryBox, turboBox, xenonBox;
        private TileButton scanButton, readButton, applyButton, applyAllButton;
        private TileButton exportButton, importButton, duplicateButton, deleteButton;
        private TileButton createGarageButton, createPlayerButton;

        private GarageScan scan;
        private bool attached;
        private bool building;
        private string targetZoneKey;
        private string savedSummary = "Saved garages: press Read garage to load the game's garage list.";
        private GtaGarage garage;

        /// <summary>Created lazily: the engine is only ready after MainForm has initialised it.</summary>
        private GtaGarage Garage
        {
            get
            {
                if (garage == null)
                    garage = new GtaGarage(host.Engine, host.Log);
                return garage;
            }
        }

        public VehiclePanel(IToolHost host)
        {
            this.host = host;
            Text = "Vehicles";

            VehicleCatalog.Load(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "vehicles.txt"));
            GarageCatalog.Load(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "garages.txt"));
            zones.AddRange(GarageCatalog.Zones);

            // Controls are assigned in BuildUi.
            BuildUi();

            PopulateModelBox();
            PopulateGarageBox();
            SetDefaults();
            UpdateButtons();
        }

        // ---- lifetime ------------------------------------------------------------------

        public void Attach(int pid)
        {
            attached = true;
            garage = null;
            UpdateButtons();
        }

        public void Detach()
        {
            attached = false;
            scan = null;
            garage = null;
            vehicleList.Items.Clear();
            if (savedBox != null)
            {
                savedBox.Items.Clear();
                savedBox.Items.Add(AutoSavedGarage);
                savedBox.SelectedIndex = 0;
            }

            savedSummary = "Saved garages: not connected.";
            garageInfo.Text = "Not connected. Connect to the game, then press Read garage.";
            UpdateButtons();
        }

        // ---- UI ------------------------------------------------------------------------

        private void BuildUi()
        {
            Section garageSection = new Section { Text = "Garage", Location = new Point(LeftX, Gap), Size = new Size(LeftWidth, 150) };
            garageSection.Controls.Add(Field("Garage", 12, 27));
            ComboBox garage = new ComboBox
            {
                Location = new Point(70, 23), Size = new Size(280, 22),
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            garageSection.Controls.Add(garage);
            scanButton = new TileButton { Text = "Read garage", Outline = true, Centered = true };
            scanButton.SetBounds(358, 22, 100, 24);
            scanButton.Click += async (s, e) => await ReadGarageAsync();
            garageSection.Controls.Add(scanButton);
            garageInfo = new Label { Location = new Point(12, 50), Size = new Size(446, 34), ForeColor = UiStyle.Muted, UseMnemonic = false };
            garageSection.Controls.Add(garageInfo);

            showAllGaragesBox = new FlatCheck
            {
                Text = "Show all garage zones (not only detected/owned)",
                Location = new Point(12, 82), Size = new Size(446, 22)
            };
            showAllGaragesBox.CheckedChanged += (s, e) => { if (!building) PopulateGarageBox(); };
            garageSection.Controls.Add(showAllGaragesBox);

            garageSection.Controls.Add(Field("Saved", 12, 108));
            savedBox = new ComboBox
            {
                Location = new Point(70, 104), Size = new Size(280, 22),
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            savedBox.Items.Add(AutoSavedGarage);
            savedBox.SelectedIndex = 0;
            garageSection.Controls.Add(savedBox);
            savedInfo = new Label { Location = new Point(12, 128), Size = new Size(446, 18), ForeColor = UiStyle.Muted, UseMnemonic = false };
            savedInfo.Text = "Saved list loads with Read garage.";
            garageSection.Controls.Add(savedInfo);

            Controls.Add(garageSection);
            garageBox = garage;
            garageBox.SelectedIndexChanged += (s, e) =>
            {
                if (building)
                    return;

                // The saved-garage choice belongs to the garage zone it was made for. Keeping it
                // after switching zones sent a pack into the previous property.
                if (savedBox != null && savedBox.Items.Count > 0)
                    savedBox.SelectedIndex = 0;

                PopulateList();
            };

            Section listSection = new Section { Text = "Vehicles", Location = new Point(LeftX, 166), Size = new Size(LeftWidth, 278) };
            vehicleList = new ListView
            {
                Location = new Point(8, 24), Size = new Size(454, 264), View = View.Details, FullRowSelect = true,
                MultiSelect = false, HideSelection = false, BorderStyle = BorderStyle.None,
                ShowItemToolTips = true,
                BackColor = Theme.Tile, ForeColor = Theme.Text, HeaderStyle = ColumnHeaderStyle.Nonclickable,
                Font = Theme.Body
            };
            vehicleList.Columns.Add("#", 34);
            vehicleList.Columns.Add("Vehicle", 210);
            vehicleList.Columns.Add("Class", 130);
            vehicleList.Columns.Add("Distance", 70);
            vehicleList.SelectedIndexChanged += (s, e) => UpdateButtons();
            listSection.Controls.Add(vehicleList);
            Controls.Add(listSection);

            Section addSection = new Section { Text = "Add vehicle", Location = new Point(LeftX, 452), Size = new Size(LeftWidth, 206) };
            addSection.Controls.Add(Field("Model", 12, 27));
            modelBox = new ComboBox
            {
                Location = new Point(70, 23), Size = new Size(384, 22),
                DropDownStyle = ComboBoxStyle.DropDown, AutoCompleteMode = AutoCompleteMode.SuggestAppend,
                AutoCompleteSource = AutoCompleteSource.ListItems, MaxDropDownItems = 18
            };
            modelBox.SelectedIndexChanged += (s, e) => UpdateButtons();
            addSection.Controls.Add(modelBox);

            addSection.Controls.Add(Field("Plate", 12, 57));
            plateBox = new TextBox { Location = new Point(70, 53), Size = new Size(130, 22), MaxLength = 8, CharacterCasing = CharacterCasing.Upper };
            addSection.Controls.Add(plateBox);
            addSection.Controls.Add(new Label
            {
                Text = "8 characters", Location = new Point(208, 57), AutoSize = true, ForeColor = UiStyle.Muted
            });

            createGarageButton = new TileButton { Text = "Create in selected garage", Primary = true, Centered = true };
            createGarageButton.SetBounds(12, 84, 222, 26);
            createGarageButton.Click += async (s, e) => await CreateAsync(true);
            addSection.Controls.Add(createGarageButton);

            createPlayerButton = new TileButton { Text = "Create at player", Centered = true };
            createPlayerButton.SetBounds(242, 84, 216, 26);
            createPlayerButton.Click += async (s, e) => await CreateAsync(false);
            addSection.Controls.Add(createPlayerButton);

            duplicateButton = new TileButton { Text = "Duplicate selected here", Centered = true };
            duplicateButton.SetBounds(12, 116, 222, 26);
            duplicateButton.Click += async (s, e) => await DuplicateAsync();
            addSection.Controls.Add(duplicateButton);

            deleteButton = new TileButton { Text = "Delete selected vehicle", Outline = true, Centered = true };
            deleteButton.SetBounds(242, 116, 216, 26);
            deleteButton.Click += async (s, e) => await DeleteAsync();
            addSection.Controls.Add(deleteButton);

            catalogInfo = new Label { Location = new Point(12, 148), Size = new Size(446, 50), ForeColor = UiStyle.Muted, UseMnemonic = false };
            addSection.Controls.Add(catalogInfo);
            Controls.Add(addSection);

            // ---- colours ---------------------------------------------------------------
            Section colours = new Section { Text = "Colours", Location = new Point(RightX, Gap), Size = new Size(RightWidth, 214) };
            colours.Controls.Add(Field("Primary", 12, 27));
            primaryBox = Number(80, 23, 48, 0, 160);
            colours.Controls.Add(primaryBox);
            colours.Controls.Add(Field("Secondary", 140, 27));
            secondaryBox = Number(216, 23, 48, 0, 160);
            colours.Controls.Add(secondaryBox);
            colours.Controls.Add(Field("Pearl", 276, 27));
            pearlBox = Number(322, 23, 48, 0, 160);
            colours.Controls.Add(pearlBox);
            colours.Controls.Add(Field("Wheel", 378, 27));
            wheelColorBox = Number(428, 23, 48, 0, 160);
            colours.Controls.Add(wheelColorBox);

            colours.Controls.Add(Field("Interior", 12, 59));
            interiorBox = Number(80, 55, 48, 0, 160);
            colours.Controls.Add(interiorBox);
            colours.Controls.Add(Field("Dashboard", 140, 59));
            dashboardBox = Number(216, 55, 48, 0, 160);
            colours.Controls.Add(dashboardBox);
            colours.Controls.Add(Field("Livery", 276, 59));
            liveryBox = Number(322, 55, 48, -1, 255);
            colours.Controls.Add(liveryBox);
            colours.Controls.Add(Field("Mod kit", 378, 59));
            modKitBox = Number(428, 55, 48, 0, 255);
            colours.Controls.Add(modKitBox);

            colours.Controls.Add(Field("Crew RGB", 12, 91));
            customPrimaryRBox = Number(100, 87, 42, 0, 255);
            customPrimaryGBox = Number(146, 87, 42, 0, 255);
            customPrimaryBBox = Number(192, 87, 42, 0, 255);
            colours.Controls.AddRange(new Control[] { customPrimaryRBox, customPrimaryGBox, customPrimaryBBox });
            customPrimaryBox = new FlatCheck { Text = "Use as custom primary", Location = new Point(246, 89), Size = new Size(220, 22) };
            colours.Controls.Add(customPrimaryBox);

            colours.Controls.Add(Field("Secondary RGB", 12, 123));
            customSecondaryRBox = Number(118, 119, 42, 0, 255);
            customSecondaryGBox = Number(164, 119, 42, 0, 255);
            customSecondaryBBox = Number(210, 119, 42, 0, 255);
            colours.Controls.AddRange(new Control[] { customSecondaryRBox, customSecondaryGBox, customSecondaryBBox });
            customSecondaryBox = new FlatCheck { Text = "Use as custom secondary", Location = new Point(264, 121), Size = new Size(212, 22) };
            colours.Controls.Add(customSecondaryBox);

            colours.Controls.Add(Field("Tyre smoke", 12, 155));
            smokeRBox = Number(100, 151, 42, 0, 255);
            smokeGBox = Number(146, 151, 42, 0, 255);
            smokeBBox = Number(192, 151, 42, 0, 255);
            colours.Controls.AddRange(new Control[] { smokeRBox, smokeGBox, smokeBBox });
            colours.Controls.Add(new Label
            {
                Text = "0-160 = game colour index.\r\nRGB applies a custom paint.",
                Location = new Point(246, 149), Size = new Size(226, 34), ForeColor = UiStyle.Muted, UseMnemonic = false
            });
            Controls.Add(colours);

            // ---- wheels and windows ----------------------------------------------------
            Section wheels = new Section { Text = "Wheels & windows", Location = new Point(RightX, 230), Size = new Size(RightWidth, 100) };
            wheels.Controls.Add(Field("Wheel type", 12, 28));
            wheelTypeBox = new ComboBox
            {
                Location = new Point(90, 24), Size = new Size(150, 22), DropDownStyle = ComboBoxStyle.DropDownList
            };
            wheelTypeBox.Items.AddRange(WheelTypes);
            wheelTypeBox.SelectedIndex = 0;
            wheels.Controls.Add(wheelTypeBox);

            wheels.Controls.Add(Field("Front", 252, 28));
            frontWheelBox = Number(300, 24, 48, -1, 50);
            wheels.Controls.Add(frontWheelBox);
            wheels.Controls.Add(Field("Rear", 360, 28));
            rearWheelBox = Number(408, 24, 48, -1, 50);
            wheels.Controls.Add(rearWheelBox);

            wheels.Controls.Add(Field("Tint", 12, 60));
            windowTintBox = new ComboBox
            {
                Location = new Point(90, 56), Size = new Size(150, 22), DropDownStyle = ComboBoxStyle.DropDownList
            };
            windowTintBox.Items.AddRange(WindowTints);
            windowTintBox.SelectedIndex = 0;
            wheels.Controls.Add(windowTintBox);

            wheels.Controls.Add(Field("Plate style", 252, 60));
            plateIndexBox = Number(322, 56, 48, 0, 20);
            wheels.Controls.Add(plateIndexBox);
            wheels.Controls.Add(Field("Xenon", 382, 60));
            xenonColorBox = Number(432, 56, 48, -1, 30);
            wheels.Controls.Add(xenonColorBox);
            Controls.Add(wheels);

            // ---- performance -----------------------------------------------------------
            Section performance = new Section { Text = "Performance mods", Location = new Point(RightX, 338), Size = new Size(RightWidth, 98) };
            performance.Controls.Add(Field("Engine", 12, 28));
            engineBox = Number(80, 24, 42, -1, 10);
            performance.Controls.Add(engineBox);
            performance.Controls.Add(Field("Brakes", 132, 28));
            brakesBox = Number(192, 24, 42, -1, 10);
            performance.Controls.Add(brakesBox);
            performance.Controls.Add(Field("Trans", 244, 28));
            transBox = Number(300, 24, 42, -1, 10);
            performance.Controls.Add(transBox);
            performance.Controls.Add(Field("Susp", 352, 28));
            suspBox = Number(408, 24, 42, -1, 10);
            performance.Controls.Add(suspBox);
            performance.Controls.Add(Field("Armor", 12, 60));
            armorBox = Number(80, 56, 42, -1, 10);
            performance.Controls.Add(armorBox);
            turboBox = new FlatCheck { Text = "Turbo (mod 18)", Location = new Point(150, 57), Size = new Size(120, 22) };
            performance.Controls.Add(turboBox);
            xenonBox = new FlatCheck { Text = "Xenon (mod 22)", Location = new Point(280, 57), Size = new Size(120, 22) };
            performance.Controls.Add(xenonBox);
            Controls.Add(performance);

            // ---- actions ---------------------------------------------------------------
            Section actions = new Section { Text = "Apply", Location = new Point(RightX, 444), Size = new Size(RightWidth, 214) };
            readButton = new TileButton { Text = "Read selected vehicle", Centered = true };
            readButton.SetBounds(12, 26, 222, 28);
            readButton.Click += async (s, e) => await ReadSelectedAsync();
            actions.Controls.Add(readButton);

            applyButton = new TileButton { Text = "Apply to selected", Primary = true, Centered = true };
            applyButton.SetBounds(242, 26, 232, 28);
            applyButton.Click += async (s, e) => await ApplySelectedAsync();
            actions.Controls.Add(applyButton);

            applyAllButton = new TileButton { Text = "Apply to all vehicles in this garage", Outline = true, Centered = true };
            applyAllButton.SetBounds(12, 62, 462, 28);
            applyAllButton.Click += async (s, e) => await ApplyAllAsync();
            actions.Controls.Add(applyAllButton);

            exportButton = new TileButton { Text = "Export garage pack...", Centered = true };
            exportButton.SetBounds(12, 98, 222, 28);
            exportButton.Click += async (s, e) => await ExportPackAsync();
            actions.Controls.Add(exportButton);

            importButton = new TileButton { Text = "Inject pack...", Centered = true };
            importButton.SetBounds(242, 98, 232, 28);
            importButton.Click += async (s, e) => await ImportPackAsync();
            actions.Controls.Add(importButton);

            writeModKitBox = new FlatCheck
            {
                Text = "Write mod kit value (kit index 0-255; 0 = stock)",
                Location = new Point(12, 132), Size = new Size(462, 22)
            };
            actions.Controls.Add(writeModKitBox);

            actionInfo = new Label { Location = new Point(12, 157), Size = new Size(462, 50), ForeColor = UiStyle.Muted, UseMnemonic = false };
            actionInfo.Text = "Read fills the editor with the values of the selected vehicle. Apply writes exactly the values shown. " +
                               "Nothing is written to the cloud save: the game still owns saving when you leave the garage.";
            actions.Controls.Add(actionInfo);
            Controls.Add(actions);

            catalogInfo.Text = BuildCatalogInfo();
        }

        private Label Field(string text, int x, int y)
        {
            return new Label { Text = text, Location = new Point(x, y), AutoSize = true, ForeColor = UiStyle.Muted };
        }

        private NumberBox Number(int x, int y, int width, int minimum, int maximum)
        {
            return new NumberBox { Location = new Point(x, y), Width = width, Minimum = minimum, Maximum = maximum, Value = minimum };
        }

        private string BuildCatalogInfo()
        {
            string vehicles = VehicleCatalog.Loaded
                ? $"{VehicleCatalog.All.Count:N0} vehicle models loaded."
                : (VehicleCatalog.LoadError ?? "vehicle catalog missing.");
            string garages = GarageCatalog.Loaded
                ? $"{zones.Count} garage zones loaded, {GarageCatalog.Detected.Count} detected."
                : (GarageCatalog.LoadError ?? "garage catalog missing.");

            return vehicles + " " + garages + "\r\n" +
                   "The garage list shows the interiors seen so far plus every garage in the game's saved-garage " +
                   "list, by name, so a garage is listed even when its interior was never visited. Tick " +
                   "\"Show all\" to also list empty or unvisited garages. Edits are made to the live vehicles.";
        }

        private void PopulateModelBox()
        {
            building = true;
            try
            {
                modelBox.Items.Clear();
                foreach (VehicleInfo info in VehicleCatalog.All)
                    modelBox.Items.Add(info);

                VehicleInfo adder;
                if (VehicleCatalog.TryGetModel("adder", out adder))
                    modelBox.SelectedItem = adder;
                else if (modelBox.Items.Count > 0)
                    modelBox.SelectedIndex = 0;
            }
            finally
            {
                building = false;
            }
        }

        private void PopulateGarageBox(bool preferCurrent = false)
        {
            GarageZone previous = garageBox.SelectedItem as GarageZone;
            string keep = previous != null ? previous.Key : null;
            GarageZone current = scan != null ? scan.CurrentZone : null;

            building = true;
            try
            {
                garageBox.Items.Clear();
                foreach (GarageZone zone in VisibleZones())
                    garageBox.Items.Add(zone);

                // Every garage from the game's saved-garage list, by name. The game does not
                // expose interior positions or property names, so a name entry is the only way a
                // garage whose interior is not in garages.txt can be selected at all.
                foreach (GarageZone propertyZone in SavedPropertyZones())
                {
                    if (!garageBox.Items.Cast<GarageZone>().Any(z =>
                            string.Equals(z.Key, propertyZone.Key, StringComparison.OrdinalIgnoreCase)))
                    {
                        garageBox.Items.Add(propertyZone);
                    }
                }

                // An interior that is not in garages.txt gets a synthetic "Current garage" zone so
                // the freshly read cars are visible and can be exported.
                GarageZone currentZone = scan != null ? scan.CurrentZone : null;
                if (currentZone != null && !currentZone.IsWorld &&
                    !garageBox.Items.Cast<GarageZone>().Any(z => string.Equals(z.Key, currentZone.Key, StringComparison.OrdinalIgnoreCase)))
                {
                    garageBox.Items.Add(currentZone);
                }

                // Every live car around the player, including cars that belong to another player.
                // This is the view to use inside someone else's garage.
                GarageZone currentAll = scan != null ? scan.CurrentAllZone : null;
                if (currentAll != null &&
                    !garageBox.Items.Cast<GarageZone>().Any(z => string.Equals(z.Key, currentAll.Key, StringComparison.OrdinalIgnoreCase)))
                {
                    garageBox.Items.Add(currentAll);
                }

                // A virtual zone with every car the game has saved in a garage. It is always
                // available, even when the player is not inside an interior or the live pool is
                // empty, so Read garage can never hide a stored car.
                GarageZone savedZone = scan != null ? scan.SavedZone : null;
                if (savedZone != null &&
                    !garageBox.Items.Cast<GarageZone>().Any(z => string.Equals(z.Key, savedZone.Key, StringComparison.OrdinalIgnoreCase)))
                {
                    garageBox.Items.Add(savedZone);
                }

                // Every live car in the pool, whatever garage zone it happens to sit in.
                GarageZone allLive = scan != null ? scan.AllLiveZone : null;
                if (allLive != null &&
                    !garageBox.Items.Cast<GarageZone>().Any(z => string.Equals(z.Key, allLive.Key, StringComparison.OrdinalIgnoreCase)))
                {
                    garageBox.Items.Add(allLive);
                }

                garageBox.Items.Add(world);

                // After Read garage, show the garage the player is standing in. Keeping the
                // previous selection made a fresh scan of another property look empty, which
                // looked exactly like cars were missing. If that garage still has no cars, show
                // the saved-data view instead of an empty list.
                int index = -1;
                if (preferCurrent && current != null)
                {
                    index = IndexOfZone(current.Key);
                    GarageZone savedViewZone = scan.SavedZone;
                    if (scan.ForZone(current).Count == 0)
                    {
                        // No car was matched to the fixed zone; prefer the live interior view,
                        // then the game's stored-car view.
                        GarageZone allHere = scan.CurrentAllZone;
                        if (allHere != null && scan.ForZone(allHere).Count > 0)
                            index = IndexOfZone(allHere.Key);
                        else if (savedViewZone != null && scan.ForZone(savedViewZone).Count > 0)
                            index = IndexOfZone(savedViewZone.Key);
                    }
                }
                if (index < 0)
                    index = IndexOfZone(keep);
                if (index < 0 && current != null)
                    index = IndexOfZone(current.Key);
                if (index < 0)
                    index = 0;

                if (garageBox.Items.Count > 0)
                    garageBox.SelectedIndex = index;

                GarageZone chosenTarget = garageBox.SelectedItem as GarageZone;
                string chosenKey = chosenTarget != null ? chosenTarget.Key : null;
                if (savedBox != null && savedBox.Items.Count > 0 &&
                    !string.Equals(chosenKey, targetZoneKey, StringComparison.OrdinalIgnoreCase))
                {
                    // Read garage can move the selection to another property; the saved-garage
                    // choice from the previous zone must not follow it.
                    savedBox.SelectedIndex = 0;
                    targetZoneKey = chosenKey;
                }
            }
            finally
            {
                building = false;
            }
        }

        /// <summary>
        /// By default only garages that were detected with vehicles in them (or the garage the
        /// player is standing in) are offered, not every garage that exists in the game.
        /// </summary>
        private IEnumerable<GarageZone> VisibleZones()
        {
            if (showAllGaragesBox != null && showAllGaragesBox.Checked)
                return zones;

            string currentKey = scan != null && scan.CurrentZone != null ? scan.CurrentZone.Key : null;
            return zones.Where(zone => GarageCatalog.IsDetected(zone.Key) ||
                                       (currentKey != null && string.Equals(zone.Key, currentKey, StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>
        /// Every garage from the game's saved-garage list, occupied garages first and named after
        /// their cars. They are always listed, so a garage can never be missing just because its
        /// interior was never visited or because it is currently empty.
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

        private void SetDefaults()
        {
            SetNumber(primaryBox, 0);
            SetNumber(secondaryBox, 0);
            SetNumber(pearlBox, 0);
            SetNumber(wheelColorBox, 0);
            SetNumber(interiorBox, 0);
            SetNumber(dashboardBox, 0);
            SetNumber(liveryBox, -1);
            SetNumber(modKitBox, 0);
            SetNumber(customPrimaryRBox, 0);
            SetNumber(customPrimaryGBox, 0);
            SetNumber(customPrimaryBBox, 0);
            SetNumber(customSecondaryRBox, 0);
            SetNumber(customSecondaryGBox, 0);
            SetNumber(customSecondaryBBox, 0);
            SetNumber(smokeRBox, 0);
            SetNumber(smokeGBox, 0);
            SetNumber(smokeBBox, 0);
            SetNumber(frontWheelBox, -1);
            SetNumber(rearWheelBox, -1);
            SetNumber(plateIndexBox, 0);
            SetNumber(xenonColorBox, -1);
            SetNumber(engineBox, -1);
            SetNumber(brakesBox, -1);
            SetNumber(transBox, -1);
            SetNumber(suspBox, -1);
            SetNumber(armorBox, -1);
            wheelTypeBox.SelectedIndex = 0;
            windowTintBox.SelectedIndex = 0;
            customPrimaryBox.Checked = false;
            customSecondaryBox.Checked = false;
            turboBox.Checked = false;
            xenonBox.Checked = false;
            plateBox.Text = string.Empty;
        }

        // ---- list ----------------------------------------------------------------------

        private GarageZone SelectedZone()
        {
            return garageBox.SelectedItem as GarageZone ?? world;
        }

        private VehicleEntity SelectedVehicle()
        {
            return vehicleList.SelectedItems.Count > 0 ? vehicleList.SelectedItems[0].Tag as VehicleEntity : null;
        }

        private void PopulateList()
        {
            vehicleList.BeginUpdate();
            try
            {
                vehicleList.Items.Clear();
                if (scan == null)
                    return;

                GarageZone zone = SelectedZone();
                List<VehicleEntity> vehicles = scan.ForZone(zone);
                int number = 1;
                foreach (VehicleEntity vehicle in vehicles)
                {
                    ListViewItem item = new ListViewItem(number.ToString());
                    item.SubItems.Add(vehicle.Stored ? vehicle.Title + " [stored]" : vehicle.Title);
                    item.SubItems.Add(vehicle.Stored ? "saved garage" :
                        (string.IsNullOrWhiteSpace(vehicle.ClassName) ? "-" : vehicle.ClassName));
                    item.SubItems.Add(vehicle.Stored ? "stored" :
                        (zone.IsWorld ? "-" :
                         (GarageZone.IsVirtualKey(zone.Key) ? $"{vehicle.PlayerDistance:0} m" : $"{vehicle.Distance:0} m")));
                    if (vehicle.Stored)
                    {
                        item.ToolTipText = string.IsNullOrWhiteSpace(vehicle.Garage)
                            ? "Stored in the game's saved garage data (not spawned)."
                            : $"Stored in {vehicle.Garage} slot {vehicle.Slot} (not spawned).";
                    }
                    item.Tag = vehicle;
                    vehicleList.Items.Add(item);
                    number++;
                }
            }
            finally
            {
                vehicleList.EndUpdate();
            }

            UpdateInfo();
            UpdateButtons();
        }

        private void UpdateInfo()
        {
            if (savedInfo != null)
                savedInfo.Text = savedSummary;

            if (scan == null)
            {
                garageInfo.Text = attached
                    ? "Press Read garage to scan the live vehicle pool."
                    : "Not connected. Connect to the game, then press Read garage.";
                return;
            }

            string where = scan.CurrentZone != null
                ? "inside " + scan.CurrentZone.Name
                : "not inside a known garage";
            GarageZone shown = SelectedZone();
            int stored = shown != null ? scan.ForZone(shown).Count(v => v.Stored) : 0;
            if (shown != null && GarageZone.IsVirtualKey(shown.Key) && !GarageZone.IsSavedKey(shown.Key))
            {
                garageInfo.Text = $"{scan.Vehicles.Count} live vehicle(s) in the pool - " +
                                  $"{scan.ForZone(shown).Count} shown in '{shown.Name}'. Player {where}.";
                return;
            }

            if (shown != null && GarageZone.IsSavedKey(shown.Key))
            {
                garageInfo.Text = $"{scan.Vehicles.Count} live vehicles - {stored} parked car(s) from " +
                                  $"the game's saved garage data. Player {where}.";
                return;
            }

            if (shown != null && GarageZone.IsPropertyKey(shown.Key))
            {
                int count = scan.ForZone(shown).Count;
                garageInfo.Text = $"{shown.Name}: {count} car(s) from the game's saved garage list " +
                                  $"(identified by name, not by an interior position). Player {where}.";
                return;
            }

            garageInfo.Text = $"{scan.Vehicles.Count} live vehicles - {scan.ZoneVehicleCount} in " +
                              $"{GarageCatalog.Detected.Count} detected garage(s) - {scan.World.Count} elsewhere. " +
                              $"Player {where}." +
                              (stored > 0 ? $" {stored} stored car(s) shown from the game's saved garage data." : string.Empty);
        }

        private void UpdateButtons()
        {
            bool hasVehicle = SelectedVehicle() != null;
            bool liveVehicle = hasVehicle && !SelectedVehicle().Stored;
            GarageZone zone = SelectedZone();
            bool garageZone = zone != null && !zone.IsWorld && !GarageZone.IsVirtualKey(zone.Key);
            bool savedView = zone != null && GarageZone.IsSavedKey(zone.Key);
            bool virtualView = zone != null && GarageZone.IsVirtualKey(zone.Key);
            bool hasList = scan != null && scan.ForZone(zone).Count > 0;
            bool hasLiveList = scan != null && scan.ForZone(zone).Any(v => !v.Stored);
            bool hasModel = modelBox.SelectedItem is VehicleInfo;
            bool explicitSaved = SelectedSavedProperty() != null;
            bool canCreateInGarage = !virtualView &&
                ((garageZone && !savedView) || (scan != null && scan.CurrentZone != null) || explicitSaved);

            scanButton.Enabled = attached;
            readButton.Enabled = attached && hasVehicle;
            applyButton.Enabled = attached && liveVehicle;
            duplicateButton.Enabled = attached && liveVehicle;
            deleteButton.Enabled = attached && liveVehicle;
            applyAllButton.Enabled = attached && hasLiveList;
            exportButton.Enabled = attached && hasList;
            importButton.Enabled = attached && !savedView && (garageZone || explicitSaved);
            createGarageButton.Enabled = attached && hasModel && canCreateInGarage && !savedView;
            createPlayerButton.Enabled = attached && hasModel;
        }

        // ---- operations ----------------------------------------------------------------

        private async Task ReadGarageAsync()
        {
            GarageScan found = null;
            string savedNote = null;
            await host.RunAsync("Read garage", VehicleNatives.Scan, VehicleNatives.All,
                context =>
                {
                    // Find the game's saved garage list first: Scan adds the cars stored in the
                    // garage the player is standing in, which is the only source when the live
                    // vehicle pool is empty inside an apartment. Once the structures are located,
                    // reuse them and only refresh their contents: re-locating on every press was
                    // slow and occasionally missed, which made the garage look unstable.
                    try
                    {
                        if (Garage.Saved.Ready && Garage.Saved.Refresh())
                            savedNote = "Saved garages: " + Garage.Saved.Summary();
                        else if (Garage.LocateSaved())
                            savedNote = "Saved garages: " + Garage.Saved.Summary();
                        else
                            savedNote = "Saved garages: " + (Garage.Saved.LastError ?? "not located");
                    }
                    catch (Exception ex)
                    {
                        savedNote = "Saved garages: " + ex.Message;
                    }

                    found = Garage.Scan(zones, context.Tick);

                    return new OptionResult
                    {
                        Written = found.Vehicles.Count,
                        Note = $"{found.Vehicles.Count} live vehicles in {found.ByZone.Count} garage zones"
                    };
                }, null, changesStats: false, needsCharacter: false);

            if (found == null)
                return;

            scan = found;
            savedSummary = savedNote;
            PopulateGarageBox(true);
            PopulateList();
            RefreshSavedBox();
            SetNumber(frontWheelBox, -1);
            SetNumber(rearWheelBox, -1);

            if (found.CurrentZone != null)
                host.Log("Garage: the player is inside " + found.CurrentZone.Name + ".");
            else
                host.Log("Garage: no garage interior was detected around the player. Your garages from the " +
                         "game's saved list are listed by name in the Garage box, so you can still pick one.");

            GarageZone shownZone = SelectedZone();
            if (found.CurrentZone != null && shownZone != null && GarageZone.IsSavedKey(shownZone.Key) &&
                found.ForZone(found.CurrentZone).Count == 0)
            {
                host.Log("Garage: no cars were grouped in " + found.CurrentZone.Name +
                         "; showing the game's saved garage cars instead.");
            }
        }

        /// <summary>Fills the saved-garage selector from the game's own garage list.</summary>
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

                // List every garage the game has in its saved-garage array, not just the ones with
                // a free slot: a full garage is still one of the player's garages and must be
                // visible (storing into it then reports "is full" instead of hiding it).
                List<GarageProperty> list = Garage.Saved.MpsvReady
                    ? Garage.Saved.SnapshotProperties()
                    : new List<GarageProperty>();

                int selected = 0;
                int shown = 0;
                foreach (GarageProperty property in list
                             .OrderByDescending(p => p.Used)
                             .ThenBy(p => p.Index))
                {
                    int index = savedBox.Items.Add(property);
                    shown++;
                    if (property.Index == keep)
                        selected = index;
                }

                if (shown == 0)
                    savedInfo.Text = "Saved garages: none read yet. Press Read saved garages.";

                savedBox.SelectedIndex = selected;
            }
            finally
            {
                building = false;
            }

            savedSummary = Garage.Saved.Ready
                ? "Saved garages: " + Garage.Saved.Summary()
                : "Saved garages: " + (Garage.Saved.LastError ?? "not located");
            UpdateInfo();
        }

        private GarageProperty SelectedSavedProperty()
        {
            return savedBox != null ? savedBox.SelectedItem as GarageProperty : null;
        }

        /// <summary>
        /// The saved garage property a car created in <paramref name="zone"/> is stored in. An
        /// explicit dropdown selection wins; otherwise the zone is matched by name (then by
        /// slot count) to exactly one property, so a create can never land in an unrelated
        /// garage the way the old "first garage with a free slot" heuristic did.
        /// </summary>
        private GarageProperty SavedTargetForZone(GarageZone zone)
        {
            GarageProperty selected = SelectedSavedProperty();
            if (selected != null)
                return selected;

            if (zone == null || zone.IsWorld || GarageZone.IsVirtualKey(zone.Key))
                return null;

            // Entries built from the saved-garage list already identify the property.
            if (zone.IsProperty)
                return Garage.Saved.PropertyByIndex(zone.PropertyIndex);

            List<VehicleEntity> inZone = scan != null ? scan.ForZone(zone) : null;
            return Garage.Saved.PropertyForZone(zone.Name, zone.Key, zone.Capacity, inZone);
        }

        private async Task ReadSelectedAsync()
        {
            VehicleEntity vehicle = SelectedVehicle();
            if (vehicle == null)
                return;

            VehicleSettings settings = null;
            await host.RunAsync("Read vehicle", VehicleNatives.Read, VehicleNatives.All,
                context =>
                {
                    settings = Garage.ReadSettings(vehicle, context);
                    return new OptionResult { Written = 1, Note = $"{vehicle.Title} read" };
                }, null, changesStats: false, needsCharacter: false);

            if (settings != null)
                FillSettings(settings);
        }

        private async Task ApplySelectedAsync()
        {
            VehicleEntity vehicle = SelectedVehicle();
            if (vehicle == null)
                return;

            VehicleSettings settings = ReadSettingsFromUi();
            await host.RunAsync($"Apply to {vehicle.Title}", VehicleNatives.Edit, VehicleNatives.All,
                context => Garage.Apply(vehicle, settings, context),
                "Apply the editor values to this vehicle?", changesStats: false, needsCharacter: false);
        }

        private async Task ApplyAllAsync()
        {
            if (scan == null)
                return;

            GarageZone zone = SelectedZone();
            List<VehicleEntity> vehicles = scan.ForZone(zone);
            if (vehicles.Count == 0)
            {
                host.Log("There are no vehicles in the selected garage.");
                return;
            }

            VehicleSettings settings = ReadSettingsFromUi();
            List<VehicleEntity> copy = vehicles.ToList();
            await host.RunAsync($"Apply to {copy.Count} vehicles", VehicleNatives.Edit, VehicleNatives.All,
                context =>
                {
                    OptionResult total = new OptionResult();
                    for (int i = 0; i < copy.Count; i++)
                    {
                        context.Tick(i, copy.Count);
                        if (copy[i].Stored)
                        {
                            total.Failed++;
                            continue;
                        }

                        OptionResult one = Garage.Apply(copy[i], settings, null, false);
                        total.Written += one.Written;
                        total.Failed += one.Failed;
                    }

                    total.Note = $"{copy.Count} vehicle(s): {total.Written} writes, {total.Failed} failed";
                    return total;
                }, $"Apply the editor values to all {copy.Count} vehicle(s) in {zone.Name}?",
                changesStats: false, needsCharacter: false);
        }

        private async Task CreateAsync(bool inGarage)
        {
            VehicleInfo info = modelBox.SelectedItem as VehicleInfo;
            if (info == null)
            {
                host.Log("Choose a vehicle model first.");
                return;
            }

            GarageZone zone = inGarage ? SelectedZone() : world;
            GarageProperty explicitSaved = SelectedSavedProperty();
            if (inGarage && (zone == null || zone.IsWorld))
            {
                // An explicitly chosen saved garage is enough: its interior position does not
                // need to be known, because the car is created next to the player and stored there.
                if (explicitSaved != null)
                    zone = GarageZone.ForProperty(explicitSaved);
                else
                    zone = scan != null ? scan.CurrentZone : null;
            }
            if (inGarage && (zone == null || zone.IsWorld))
            {
                host.Log("Choose a garage first, or pick a saved garage in the list, or use Create at player.");
                return;
            }

            if (inGarage && scan != null && !zone.IsProperty &&
                (scan.CurrentZone == null || !string.Equals(scan.CurrentZone.Key, zone.Key, StringComparison.OrdinalIgnoreCase)))
            {
                host.Log($"Garage: you are not standing inside {zone.Name} right now, so the vehicle is placed at the garage's saved position.");
            }

            VehicleSettings settings = ReadSettingsFromUi();
            settings.Model = info.Model;
            settings.ModelHash = info.Hash;
            int slot = scan != null ? scan.ForZone(zone).Count : 0;
            List<VehicleEntity> inZone = scan != null ? scan.ForZone(zone) : null;
            // Only a garage create stores into the saved-garage list; "Create at player" stays a
            // plain world spawn even when a saved garage happens to be selected in the list.
            GarageProperty savedTarget = inGarage ? SavedTargetForZone(zone) : null;

            VehicleEntity created = null;
            await host.RunAsync($"Create {info.Label}", VehicleNatives.Spawn, VehicleNatives.All,
                context =>
                {
                    OptionResult result = new OptionResult();
                    created = Garage.Create(info.Hash, settings, zone, slot, context, result, inZone, savedTarget);
                    return result;
                },
                inGarage
                    ? $"Create {info.Label} in {zone.Name}?"
                    : $"Create {info.Label} in front of the player?",
                changesStats: false, needsCharacter: false);

            if (created != null)
            {
                host.Log(created.Stored
                    ? $"Vehicle Editor: stored {info.Label} in {zone.Name}."
                    : $"Vehicle Editor: created {info.Label} (handle {created.Handle}).");
                TrackCreated(created);
                if (inGarage)
                    RefreshSavedBox();
            }
        }

        private async Task DuplicateAsync()
        {
            VehicleEntity source = SelectedVehicle();
            if (source == null)
                return;
            if (source.ModelHash == 0)
            {
                host.Log("The model of this vehicle could not be identified, so it cannot be duplicated.");
                return;
            }

            GarageZone zone = source.Zone;
            if (zone == null || zone.IsWorld)
            {
                // A street car has no garage; duplicating it into the garage selected above is
                // what puts the copy into the saved garage list.
                GarageZone selected = SelectedZone();
                if (selected != null && !selected.IsWorld)
                    zone = selected;
                else
                    zone = source.Zone ?? world;
            }

            int slot = scan != null ? scan.ForZone(zone).Count : 0;
            List<VehicleEntity> inZone = scan != null ? scan.ForZone(zone) : null;
            GarageProperty savedTarget = SavedTargetForZone(zone);
            List<string> required = VehicleNatives.Read.Concat(VehicleNatives.Spawn).Distinct().ToList();

            VehicleEntity created = null;
            await host.RunAsync($"Duplicate {source.Title}", required, VehicleNatives.All,
                context =>
                {
                    OptionResult result = new OptionResult();
                    VehicleSettings settings = Garage.ReadSettings(source, null);
                    created = Garage.Create(source.ModelHash, settings, zone, slot, context, result, inZone, savedTarget);
                    return result;
                }, $"Create a copy of {source.Title}?", changesStats: false, needsCharacter: false);

            if (created != null)
            {
                host.Log($"Vehicle Editor: duplicated {source.Title} (handle {created.Handle}).");
                TrackCreated(created);
                if (zone != null && !zone.IsWorld)
                    RefreshSavedBox();
            }
        }

        /// <summary>Adds a freshly created vehicle to the current scan so it appears immediately.</summary>
        private void TrackCreated(VehicleEntity created)
        {
            if (scan == null || created == null)
                return;

            // A car that was written into the garage data and had its live copy removed is listed
            // by the next "Read garage"; adding it here as well would show it twice.
            if (created.Handle == 0 && created.Stored)
                return;

            scan.Vehicles.Add(created);
            if (created.Zone != null && !created.Zone.IsWorld)
            {
                List<VehicleEntity> list;
                if (!scan.ByZone.TryGetValue(created.Zone.Key, out list))
                {
                    list = new List<VehicleEntity>();
                    scan.ByZone[created.Zone.Key] = list;
                }

                list.Add(created);
                if (created.Zone.Capacity > 0 && list.Count > created.Zone.Capacity)
                    list.RemoveRange(created.Zone.Capacity, list.Count - created.Zone.Capacity);
            }
            else
            {
                scan.World.Add(created);
            }

            PopulateList();
        }

        private async Task DeleteAsync()
        {
            VehicleEntity vehicle = SelectedVehicle();
            if (vehicle == null)
                return;

            string title = vehicle.Title;
            bool deleted = false;
            await host.RunAsync($"Delete {title}", new[] { VehicleNatives.Delete }, VehicleNatives.All,
                context =>
                {
                    deleted = Garage.Delete(vehicle);
                    return new OptionResult
                    {
                        Written = deleted ? 1 : 0,
                        Failed = deleted ? 0 : 1,
                        Note = deleted ? $"{title} deleted" : "DELETE_VEHICLE failed"
                    };
                }, $"Delete {title}? This removes the live vehicle, not the cloud save.",
                changesStats: false, needsCharacter: false);

            if (deleted)
                PopulateList();
        }

        private async Task ExportPackAsync()
        {
            if (scan == null)
                return;

            GarageZone zone = SelectedZone();
            List<VehicleEntity> vehicles = scan.ForZone(zone).ToList();
            if (vehicles.Count == 0)
            {
                host.Log("There are no vehicles to export in the selected garage.");
                return;
            }

            using (SaveFileDialog dialog = new SaveFileDialog
            {
                Title = "Export garage pack",
                Filter = "Vehicle pack (*.pack)|*.pack|All files (*.*)|*.*",
                FileName = (zone.IsWorld ? "world" : zone.Key) + ".pack"
            })
            {
                if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
                    return;

                string path = dialog.FileName;
                await host.RunAsync("Export garage pack", VehicleNatives.Read, VehicleNatives.All,
                    context =>
                    {
                        // Re-scan right before reading. Cars spawn and despawn all the time, so the
                        // list from the last Read garage can be minutes old by now; a stale entity
                        // is exactly what used to abort the whole pack.
                        List<VehicleEntity> list = vehicles;
                        try
                        {
                            GarageScan fresh = Garage.Scan(zones, context.Tick);
                            List<VehicleEntity> now = fresh.ForZone(zone);
                            if (now.Count > 0)
                            {
                                list = now.ToList();
                                host.Log($"Export garage pack: re-scanned; {list.Count} live vehicle(s) in {zone.Name}.");
                            }
                            else
                            {
                                host.Log("Export garage pack: the re-scan found no live cars in this garage; " +
                                         $"using the {vehicles.Count} from the last Read garage.");
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            host.Log("Export garage pack: re-scan failed, using the last Read garage list: " + ex.Message);
                        }

                        List<VehicleSettings> settings = new List<VehicleSettings>();
                        int skipped = 0;

                        for (int i = 0; i < list.Count; i++)
                        {
                            VehicleEntity vehicle = list[i];
                            try
                            {
                                context.Tick(i, list.Count);

                                // A car can still despawn between the scan and the export. That is
                                // normal in a busy session, so skip it instead of losing the pack.
                                settings.Add(Garage.ReadSettings(vehicle, null));
                            }
                            catch (OperationCanceledException)
                            {
                                host.Log($"Export garage pack: cancelled after {settings.Count} vehicle(s); writing what was read.");
                                break;
                            }
                            catch (Exception ex)
                            {
                                skipped++;
                                host.Log($"Export garage pack: skipped {vehicle.Title}: {ex.Message}");
                            }
                        }

                        if (settings.Count == 0)
                            throw new InvalidOperationException("No vehicle in the selected garage could be read for export.");

                        VehiclePack.Write(path, zone.Name, settings);
                        host.Log($"Export garage pack: wrote {settings.Count} vehicle(s) to {path}" +
                                 (skipped > 0 ? $", skipped {skipped} that had despawned." : "."));
                        return new OptionResult
                        {
                            Written = settings.Count,
                            Failed = skipped,
                            Note = $"Exported {settings.Count} vehicle(s) to {Path.GetFileName(path)}" +
                                   (skipped > 0 ? $" (skipped {skipped} that had despawned)" : string.Empty)
                        };
                    }, null, changesStats: false, needsCharacter: false);
            }
        }

        private async Task ImportPackAsync()
        {
            GarageZone zone = SelectedZone();
            if ((zone == null || zone.IsWorld) && SelectedSavedProperty() != null)
                zone = GarageZone.ForProperty(SelectedSavedProperty());
            if (zone == null || zone.IsWorld)
            {
                host.Log("Choose a garage first, or pick a saved garage in the list, before injecting a pack.");
                return;
            }

            using (OpenFileDialog dialog = new OpenFileDialog
            {
                Title = "Inject vehicle pack",
                Filter = "Vehicle pack (*.pack;*.txt)|*.pack;*.txt|All files (*.*)|*.*"
            })
            {
                if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
                    return;

                List<VehicleSettings> pack;
                string packGarage;
                try
                {
                    pack = VehiclePack.Read(dialog.FileName, out packGarage);
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Cannot read the pack:\n" + ex.Message, "Vehicle pack", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                if (pack.Count == 0)
                {
                    host.Log("The pack contains no vehicles.");
                    return;
                }

                string source = string.IsNullOrWhiteSpace(packGarage) ? Path.GetFileName(dialog.FileName) : packGarage;

                List<VehicleEntity> inZone = scan != null ? scan.ForZone(zone) : null;
                GarageProperty savedTarget = SavedTargetForZone(zone);

                // Injecting a pack replaces the garage's cars. Without a mapped saved garage the
                // cars would only be spawned, and the game would keep showing the old stored
                // cars; the old heuristic could also write them into a different property.
                bool storesInGarage = zone != null && !zone.IsWorld &&
                                      !string.Equals(zone.Kind, "sp", StringComparison.OrdinalIgnoreCase);
                if (storesInGarage && savedTarget == null)
                {
                    host.Log($"Inject pack: could not match '{zone.Name}' to one of the game's saved garages. " +
                             "Press Read garage, then pick your garage in the saved-garages list (or tick " +
                             "'Show all garage zones' and select the matching property) so the pack replaces it " +
                             "instead of spawning loose cars.");
                    return;
                }

                // A pack larger than the garage would spawn the extra cars loose in the garage
                // (the game has nowhere to store them), so refuse before anything is cleared.
                int capacity = savedTarget != null ? savedTarget.Size : 0;
                if (capacity > 0 && pack.Count > capacity)
                {
                    host.Log($"Inject pack: {zone.Name} fits {capacity} car(s) but the pack has " +
                             $"{pack.Count}; nothing was changed. Use a pack that fits this garage.");
                    return;
                }

                // Resolve every model before anything is cleared, so a pack with an unknown
                // model cannot wipe the garage and then fail to add a replacement.
                List<uint> hashes = new List<uint>(pack.Count);                for (int i = 0; i < pack.Count; i++)
                {
                    VehicleSettings settings = pack[i];
                    uint hash = settings.ModelHash;

                    if (hash == 0)
                    {
                        VehicleInfo info;
                        if (VehicleCatalog.TryGetModel(settings.Model, out info))
                            hash = info.Hash;
                    }

                    if (hash == 0)
                    {
                        host.Log($"Inject pack: no vehicle hash for '{settings.Model}', so nothing was changed.");
                        return;
                    }

                    hashes.Add(hash);
                }

                string targetLabel = savedTarget != null &&
                    !string.Equals(savedTarget.Name, zone.Name, StringComparison.OrdinalIgnoreCase)
                    ? $"{zone.Name} (saved garage: {savedTarget.Name})"
                    : zone.Name;

                await host.RunAsync($"Inject pack ({pack.Count} vehicles)", VehicleNatives.Spawn, VehicleNatives.All,
                    context =>
                    {
                        OptionResult total = new OptionResult();
                        int created = 0;
                        int slot = 0;
                        List<VehicleEntity> made = new List<VehicleEntity>();

                        // Replace, do not append: empty the selected saved garage first.
                        if (savedTarget != null)
                        {
                            List<int> removedIds = new List<int>();
                            string clearNote;
                            int removed = Garage.Saved.ClearProperty(savedTarget, out clearNote, removedIds);
                            host.Log("Inject pack: " + clearNote + ".");

                            if (scan != null && removedIds.Count > 0)
                            {
                                HashSet<int> gone = new HashSet<int>(removedIds);
                                foreach (KeyValuePair<string, List<VehicleEntity>> pair in scan.ByZone)
                                    pair.Value.RemoveAll(v => v.Stored && gone.Contains(v.SavedId));
                                scan.Vehicles.RemoveAll(v => v.Stored && gone.Contains(v.SavedId));
                            }
                        }

                        // The live cars that belonged to the old garage are deleted as well, so
                        // they do not stay parked next to the pack after the replace.
                        int removedLive = 0;
                        if (inZone != null)
                        {
                            foreach (VehicleEntity vehicle in inZone.ToList())
                            {
                                if (vehicle == null || vehicle.Stored)
                                    continue;
                                if (Garage.Delete(vehicle))
                                {
                                    vehicle.Handle = 0;
                                    removedLive++;
                                }
                            }
                        }

                        if (removedLive > 0)
                        {
                            if (scan != null)
                            {
                                foreach (KeyValuePair<string, List<VehicleEntity>> pair in scan.ByZone)
                                    pair.Value.RemoveAll(v => !v.Stored && v.Handle == 0);
                                scan.Vehicles.RemoveAll(v => !v.Stored && v.Handle == 0);
                            }

                            host.Log($"Inject pack: deleted {removedLive} live car(s) that were in {zone.Name}.");
                        }

                        for (int i = 0; i < pack.Count; i++)
                        {
                            context.Tick(i, pack.Count);
                            VehicleSettings settings = pack[i];
                            uint hash = hashes[i];

                            VehicleEntity vehicle = Garage.Create(hash, settings, zone, slot++, null, total, inZone, savedTarget);
                            if (vehicle != null)
                            {
                                created++;
                                made.Add(vehicle);
                            }
                        }

                        foreach (VehicleEntity vehicle in made)
                            TrackCreated(vehicle);

                        total.Written += created;
                        total.Note = $"{created}/{pack.Count} vehicle(s) created in {zone.Name}";
                        return total;
                    }, $"Replace the vehicles in {targetLabel} with {pack.Count} vehicle(s) from '{source}'?",
                    changesStats: false, needsCharacter: false);

                PopulateList();
                RefreshSavedBox();
            }
        }

        // ---- settings ------------------------------------------------------------------

        private VehicleSettings ReadSettingsFromUi()
        {
            VehicleInfo info = modelBox.SelectedItem as VehicleInfo;
            return new VehicleSettings
            {
                Model = info != null ? info.Model : string.Empty,
                ModelHash = info != null ? info.Hash : 0,
                Plate = plateBox.Text.Trim(),
                PlateIndex = (int)plateIndexBox.Value,
                Primary = (int)primaryBox.Value,
                Secondary = (int)secondaryBox.Value,
                Pearlescent = (int)pearlBox.Value,
                WheelColor = (int)wheelColorBox.Value,
                Interior = (int)interiorBox.Value,
                Dashboard = (int)dashboardBox.Value,
                UseCustomPrimary = customPrimaryBox.Checked,
                CustomPrimaryR = (int)customPrimaryRBox.Value,
                CustomPrimaryG = (int)customPrimaryGBox.Value,
                CustomPrimaryB = (int)customPrimaryBBox.Value,
                UseCustomSecondary = customSecondaryBox.Checked,
                CustomSecondaryR = (int)customSecondaryRBox.Value,
                CustomSecondaryG = (int)customSecondaryGBox.Value,
                CustomSecondaryB = (int)customSecondaryBBox.Value,
                SmokeR = (int)smokeRBox.Value,
                SmokeG = (int)smokeGBox.Value,
                SmokeB = (int)smokeBBox.Value,
                WheelType = wheelTypeBox.SelectedIndex,
                FrontWheels = (int)frontWheelBox.Value,
                RearWheels = (int)rearWheelBox.Value,
                WindowTint = windowTintBox.SelectedIndex,
                Livery = (int)liveryBox.Value,
                ModKit = (int)modKitBox.Value,
                WriteModKit = writeModKitBox != null && writeModKitBox.Checked,
                XenonColor = (int)xenonColorBox.Value,
                Engine = (int)engineBox.Value,
                Brakes = (int)brakesBox.Value,
                Transmission = (int)transBox.Value,
                Suspension = (int)suspBox.Value,
                Armor = (int)armorBox.Value,
                Turbo = turboBox.Checked,
                Xenon = xenonBox.Checked
            };
        }

        private void FillSettings(VehicleSettings settings)
        {
            plateBox.Text = settings.Plate ?? string.Empty;
            SetNumber(plateIndexBox, settings.PlateIndex);
            SetNumber(primaryBox, settings.Primary);
            SetNumber(secondaryBox, settings.Secondary);
            SetNumber(pearlBox, settings.Pearlescent);
            SetNumber(wheelColorBox, settings.WheelColor);
            SetNumber(interiorBox, settings.Interior);
            SetNumber(dashboardBox, settings.Dashboard);
            SetNumber(liveryBox, settings.Livery);
            SetNumber(modKitBox, settings.ModKit);

            customPrimaryBox.Checked = settings.UseCustomPrimary;
            SetNumber(customPrimaryRBox, settings.CustomPrimaryR);
            SetNumber(customPrimaryGBox, settings.CustomPrimaryG);
            SetNumber(customPrimaryBBox, settings.CustomPrimaryB);

            customSecondaryBox.Checked = settings.UseCustomSecondary;
            SetNumber(customSecondaryRBox, settings.CustomSecondaryR);
            SetNumber(customSecondaryGBox, settings.CustomSecondaryG);
            SetNumber(customSecondaryBBox, settings.CustomSecondaryB);

            SetNumber(smokeRBox, settings.SmokeR);
            SetNumber(smokeGBox, settings.SmokeG);
            SetNumber(smokeBBox, settings.SmokeB);

            if (settings.WheelType >= 0 && settings.WheelType < wheelTypeBox.Items.Count)
                wheelTypeBox.SelectedIndex = settings.WheelType;
            if (settings.WindowTint >= 0 && settings.WindowTint < windowTintBox.Items.Count)
                windowTintBox.SelectedIndex = settings.WindowTint;

            SetNumber(frontWheelBox, settings.FrontWheels);
            SetNumber(rearWheelBox, settings.RearWheels);
            SetNumber(xenonColorBox, settings.XenonColor);
            SetNumber(engineBox, settings.Engine);
            SetNumber(brakesBox, settings.Brakes);
            SetNumber(transBox, settings.Transmission);
            SetNumber(suspBox, settings.Suspension);
            SetNumber(armorBox, settings.Armor);
            turboBox.Checked = settings.Turbo;
            xenonBox.Checked = settings.Xenon;
        }

        private static void SetNumber(NumberBox box, int value)
        {
            box.Value = Math.Max(box.Minimum, Math.Min(box.Maximum, value));
        }
    }
}
