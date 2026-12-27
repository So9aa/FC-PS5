using System;
using System.Collections.Generic;
using System.IO;

namespace Arise_RTM
{
    /// <summary>
    /// Core commands for the Tinker page. The UI never hardcodes a feature: it asks for
    /// <c>tinker_catalog</c> once, draws the returned descriptors, then sends
    /// <c>tinker_action</c> / <c>tinker_tick</c> as the user interacts. Everything runs on the
    /// core worker thread, so game access stays serialized with the rest of the tool.
    /// </summary>
    internal sealed partial class CoreServer
    {
        private TinkerRuntime tinker;

        private TinkerRuntime EnsureTinker()
        {
            if (engine == null)
                return null;

            if (tinker == null)
            {
                string settings = Path.Combine(baseDirectory, "tinker.ini");
                tinker = new TinkerRuntime(engine, roster, Log)
                {
                    SettingsPath = settings
                };
                tinker.Tunables.Load(Path.Combine(baseDirectory, "tunables.ini"));

                // "Load saved settings on startup" is part of the Tinker settings tab.
                try
                {
                    if (File.Exists(settings) &&
                        File.ReadAllText(settings).IndexOf("set.loadstartup=1", StringComparison.Ordinal) >= 0)
                    {
                        string ignored;
                        tinker.Load(out ignored);
                    }
                }
                catch { }
            }

            // The roster is recreated on every connect; keep the runtime pointed at the live one.
            tinker.Roster = roster;
            return tinker;
        }

        private Dictionary<string, object> TinkerCatalogCmd()
        {
            TinkerRuntime runtime = EnsureTinker();
            List<object> features = new List<object>();

            foreach (TinkerFeature feature in TinkerCatalog.Features)
            {
                Dictionary<string, object> item = new Dictionary<string, object>
                {
                    { "id", feature.Id },
                    { "cat", feature.Category },
                    { "group", feature.Group },
                    { "label", feature.Label },
                    { "hint", feature.Hint ?? string.Empty },
                    { "kind", KindName(feature.Kind) }
                };

                switch (feature.Kind)
                {
                    case TinkerKind.Toggle:
                        item["on"] = runtime != null ? runtime.GetBool(feature.Id) : feature.DefaultOn;
                        break;
                    case TinkerKind.Choice:
                        item["value"] = runtime != null ? runtime.GetChoice(feature.Id) : feature.DefaultValue;
                        item["options"] = feature.Options ?? new string[0];
                        break;
                    case TinkerKind.Number:
                        item["value"] = runtime != null ? runtime.GetNumber(feature.Id) : feature.DefaultValue;
                        item["min"] = feature.Min;
                        item["max"] = feature.Max;
                        break;
                    case TinkerKind.Text:
                        item["value"] = runtime != null ? runtime.GetText(feature.Id) : (feature.DefaultText ?? string.Empty);
                        break;
                }

                features.Add(item);
            }

            Dictionary<string, object> reply = Reply(true, string.Empty);
            reply["categories"] = TinkerCatalog.Categories;
            reply["features"] = features;
            return reply;
        }

        private Dictionary<string, object> TinkerActionCmd(Dictionary<string, object> a)
        {
            // "id" carries the request id, so the feature travels in "feature".
            string id = Str(a, "feature");
            if (string.IsNullOrEmpty(id))
                id = Str(a, "id");

            TinkerFeature feature = TinkerCatalog.Find(id);
            if (feature == null)
            {
                Log("Tinker: unknown feature '" + id + "'");
                return Reply(false, "Unknown Tinker feature: " + id);
            }

            if (!gameReady)
                return Reply(false, "Connect to the PS5 and to GTAV first.");

            TinkerRuntime runtime = EnsureTinker();
            if (runtime == null)
                return Reply(false, "The core engine is not ready.");

            runtime.Slot = (int)Num(a, "slot", -1) == 1 ? 1 : 0;

            object value = a != null && a.TryGetValue("value", out object raw) ? raw : null;
            string message;
            bool ok = runtime.Action(id, value, out message);
            if (!ok && !string.IsNullOrEmpty(message))
                Log("Tinker: " + id + " -> " + message);

            Dictionary<string, object> reply = Reply(ok, message ?? string.Empty);
            reply["feature"] = id;
            if (feature != null)
            {
                reply["kind"] = KindName(feature.Kind);
                switch (feature.Kind)
                {
                    case TinkerKind.Toggle: reply["on"] = runtime.GetBool(id); break;
                    case TinkerKind.Choice: reply["value"] = runtime.GetChoice(id); break;
                    case TinkerKind.Number: reply["value"] = runtime.GetNumber(id); break;
                    case TinkerKind.Text: reply["value"] = runtime.GetText(id); break;
                }
            }

            // "Load current names" fills every text field in the runtime; send them back so the
            // UI's edit boxes show what is actually stored in game (including special characters).
            if (id == "ren.load")
                reply["texts"] = runtime.SnapshotTexts();

            return reply;
        }

        private Dictionary<string, object> TinkerTickCmd(Dictionary<string, object> a)
        {
            TinkerRuntime runtime = EnsureTinker();
            if (runtime == null || !gameReady)
                return Reply(true, string.Empty);

            runtime.Slot = (int)Num(a, "slot", -1) == 1 ? 1 : 0;
            runtime.Tick();
            return Reply(true, string.Empty);
        }

        private Dictionary<string, object> TinkerSaveCmd()
        {
            TinkerRuntime runtime = EnsureTinker();
            if (runtime == null)
                return Reply(false, "The core engine is not ready.");

            string message;
            bool ok = runtime.Save(out message);
            return Reply(ok, message);
        }

        private Dictionary<string, object> TinkerLoadCmd()
        {
            TinkerRuntime runtime = EnsureTinker();
            if (runtime == null)
                return Reply(false, "The core engine is not ready.");

            string message;
            bool ok = runtime.Load(out message);
            Dictionary<string, object> reply = Reply(ok, message);
            reply["features"] = TinkerCatalogCmd()["features"];
            return reply;
        }

        private static string KindName(TinkerKind kind)
        {
            switch (kind)
            {
                case TinkerKind.Toggle: return "toggle";
                case TinkerKind.Choice: return "choice";
                case TinkerKind.Number: return "number";
                case TinkerKind.Text: return "text";
                default: return "button";
            }
        }
    }
}
