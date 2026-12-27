using System;

namespace Arise_RTM
{
    /// <summary>One explicit stat value the purchase menu writes for a property family.</summary>
    public sealed class TinkerPropertyEdit
    {
        /// <summary>Character-stat suffix; the MPx_ prefix is applied at write time.</summary>
        public readonly string Stat;
        public readonly int Value;

        public TinkerPropertyEdit(string stat, int value)
        {
            Stat = stat;
            Value = value;
        }
    }

    /// <summary>
    /// One property family: the ownership stat the game reads, the deed satellites the purchase
    /// flow writes beside it, and the decor/upgrade values the richest purchase sets.
    ///
    /// Every name here is the character-stat suffix the game's own init script uses. The MPx_
    /// placeholder resolves to MP0_/MP1_ for the selected character inside StatEngine.Hash.
    /// </summary>
    public sealed class TinkerPropertyFamily
    {
        public string Key;
        public string Label;

        /// <summary>Ownership stat suffix. Null for the hash-only family.</summary>
        public string Owner;

        /// <summary>Second ownership stat the purchase writes (house only).</summary>
        public string OwnerExtra;

        /// <summary>Deed value satellite. Never written by an unlock, only cleared.</summary>
        public string Value;

        public string Time;
        public string TimeExtra;

        /// <summary>Valid owned ids. Ids overrides this when the range is not contiguous.</summary>
        public int IdFrom;
        public int IdTo;
        public int[] Ids;

        /// <summary>Id the "unlock everything" run uses (the priciest option).</summary>
        public int UnlockId;

        /// <summary>Explicit decor / name / personnel values from the rich reference account.</summary>
        public TinkerPropertyEdit[] Edits;

        /// <summary>Upgrade suffixes to set to 1 when the family has no explicit edits.</summary>
        public string[] Upgrades;

        /// <summary>Hash-only family: live character-stat index instead of a name.</summary>
        public int OwnerIndex;
        public int OwnedValue;
        public int[] UpgradeIndexes;

        /// <summary>Apartment slot, subject to the in-game cap of five unless bypassed.</summary>
        public bool Apartment;

        public string Note;

        /// <summary>True when the ownership stat has no name and must be resolved by index.</summary>
        public bool HashOnly
        {
            get { return string.IsNullOrEmpty(Owner) && OwnerIndex > 0; }
        }

        /// <summary>Ids this family accepts, in catalogue order.</summary>
        public int[] ValidIds()
        {
            if (Ids != null && Ids.Length > 0)
                return Ids;
            int count = Math.Max(0, IdTo - IdFrom + 1);
            int[] ids = new int[count];
            for (int i = 0; i < count; i++)
                ids[i] = IdFrom + i;
            return ids;
        }

        public bool Accepts(int id)
        {
            foreach (int valid in ValidIds())
                if (valid == id)
                    return true;
            return false;
        }

        /// <summary>Nearest valid id to <paramref name="id"/>, clamped into the catalogue.</summary>
        public int Clamp(int id)
        {
            int[] ids = ValidIds();
            if (ids.Length == 0)
                return id;
            int best = ids[0];
            int bestDistance = Math.Abs(ids[0] - id);
            foreach (int valid in ids)
            {
                int distance = Math.Abs(valid - id);
                if (distance < bestDistance)
                {
                    best = valid;
                    bestDistance = distance;
                }
            }
            return best;
        }
    }
}
