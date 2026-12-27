namespace Arise_RTM
{
    /// <summary>How a Tinker entry is drawn and what kind of value it carries.</summary>
    public enum TinkerKind { Button, Toggle, Choice, Number, Text }

    /// <summary>
    /// One entry of the Tinker menu, ported from TinkerScripts.lua. The UI is generated from this
    /// descriptor, so adding a feature means adding a descriptor here plus a case in TinkerRuntime.
    /// </summary>
    public sealed class TinkerFeature
    {
        public string Id = string.Empty;
        public string Category = string.Empty;
        public string Group = string.Empty;
        public string Label = string.Empty;
        public string Hint = string.Empty;
        public TinkerKind Kind = TinkerKind.Button;

        /// <summary>Choice labels (Choice only).</summary>
        public string[] Options;

        public int Min;
        public int Max = 100;
        public int DefaultValue;
        public bool DefaultOn;
        public string DefaultText = string.Empty;

        public bool IsValueKind
        {
            get { return Kind == TinkerKind.Toggle || Kind == TinkerKind.Choice || Kind == TinkerKind.Number || Kind == TinkerKind.Text; }
        }
    }
}
