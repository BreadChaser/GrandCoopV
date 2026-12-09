using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace GrandCoopV.Core
{
    public sealed class SavedOutfitSlot
    {
        public const int MaxSlots = 8;
        public const int ComponentCount = 12;
        public const int PropCount = 8;

        public int SlotIndex { get; set; }
        public int Gender { get; set; }
        public int[] CompDraw { get; } = new int[ComponentCount];
        public int[] CompTex { get; } = new int[ComponentCount];
        public int[] PropDraw { get; } = new int[] { -1, -1, -1, -1, -1, -1, -1, -1 };
        public int[] PropTex { get; } = new int[PropCount];

        public static SavedOutfitSlot Capture(int slotIndex, int gender, int[] compDraw, int[] compTex, int[] propDraw, int[] propTex)
        {
            var s = new SavedOutfitSlot { SlotIndex = slotIndex, Gender = gender };
            for (int i = 0; i < ComponentCount; i++)
            {
                s.CompDraw[i] = (compDraw != null && i < compDraw.Length) ? Math.Max(0, compDraw[i]) : 0;
                s.CompTex[i] = (compTex != null && i < compTex.Length) ? Math.Max(0, compTex[i]) : 0;
            }
            for (int i = 0; i < PropCount; i++)
            {
                s.PropDraw[i] = (propDraw != null && i < propDraw.Length) ? Math.Max(-1, propDraw[i]) : -1;
                s.PropTex[i] = (propTex != null && i < propTex.Length) ? Math.Max(0, propTex[i]) : 0;
            }
            return s;
        }

        // Applies only clothing & accessories (preserves component 0 = head & component 2 = hair!).
        public void ApplyTo(int[] compDraw, int[] compTex, int[] propDraw, int[] propTex)
        {
            for (int c = 0; c < ComponentCount; c++)
            {
                if (c == 0 || c == 2) continue;
                if (compDraw != null && c < compDraw.Length) compDraw[c] = CompDraw[c];
                if (compTex != null && c < compTex.Length) compTex[c] = CompTex[c];
            }
            for (int p = 0; p < PropCount; p++)
            {
                if (propDraw != null && p < propDraw.Length) propDraw[p] = PropDraw[p];
                if (propTex != null && p < propTex.Length) propTex[p] = PropTex[p];
            }
        }
    }

    // Pure line-based serializer for Freemode saved outfit slots (1..8) and clothing sync helpers.
    public static class SavedOutfitSlotStore
    {
        public const int HashMichael = 0x0D7114C9;
        public const int HashFranklin = unchecked((int)0x9B22DBAFu);
        public const int HashTrevor = unchecked((int)0x9B810FA2u);

        // Maps Host's active Story Protagonist model hash to automatic outfit slot 1..3 (0 = not a protagonist).
        public static int GetAutoSlotForHostProtagonist(int hostModelHash)
        {
            if (hostModelHash == HashMichael) return 1;
            if (hostModelHash == HashFranklin) return 2;
            if (hostModelHash == HashTrevor) return 3;
            return 0;
        }

        public static string GetProtagonistLabelForSlot(int slot)
        {
            switch (slot)
            {
                case 1: return "Michael";
                case 2: return "Franklin";
                case 3: return "Trevor";
                default: return null;
            }
        }

        // Decides whether a local Freemode ped's actual worn component drawable/texture should replace
        // the configured profile value before saving/broadcasting to remote peers.
        // Handles blank/invalid GTA V DLC drawable gaps (where SET_PED_COMPONENT_VARIATION is a silent no-op)
        // and engine-redirected DLC drawables >= 256 (which RAGECOOP's 8-bit Clothes byte otherwise wraps mod 256).
        public static bool ShouldAdoptActualWornComponent(
            int configuredDrawable,
            int configuredTexture,
            int actualDrawable,
            int actualTexture,
            bool configuredSlotValid)
        {
            if (actualDrawable < 0) return false;
            int clampedTex = actualTexture < 0 ? 0 : actualTexture;
            if (actualDrawable == configuredDrawable && clampedTex == configuredTexture) return false;
            return !configuredSlotValid || actualDrawable >= 256;
        }

        // GTA V's helmet state can lock head prop slot 0 across outfit swaps; clear helmet state before
        // removing or replacing any head prop.
        public static bool ShouldClearHelmetBeforePropChange(
            int propSlot,
            int targetDrawable,
            int targetTexture,
            int currentDrawable,
            int currentTexture,
            bool isWearingHelmet)
        {
            if (propSlot != 0) return false;
            if (targetDrawable < 0)
            {
                return currentDrawable >= 0 || isWearingHelmet;
            }
            int clampedTargetTex = targetTexture < 0 ? 0 : targetTexture;
            return currentDrawable != targetDrawable || currentTexture != clampedTargetTex;
        }

        // Decides whether a local Freemode ped's prop needs reapplication (e.g. hat stripped inside a car
        // or a helmet resisted an outfit auto-swap). Skips head slot 0 while inside a vehicle so GTA V can
        // naturally hide hats under car roofs.
        public static bool ShouldReapplyLocalProp(
            int propSlot,
            int targetDrawable,
            int targetTexture,
            int actualDrawable,
            int actualTexture,
            bool isInVehicle,
            bool isWearingHelmet)
        {
            if (propSlot == 0 && isInVehicle) return false;
            if (targetDrawable < 0)
            {
                return actualDrawable >= 0 || (propSlot == 0 && isWearingHelmet);
            }
            int clampedTex = targetTexture < 0 ? 0 : targetTexture;
            return actualDrawable != targetDrawable || actualTexture != clampedTex;
        }

        public static string Serialize(IReadOnlyDictionary<int, SavedOutfitSlot> slots)
        {
            return Serialize(slots, false);
        }

        public static string Serialize(IReadOnlyDictionary<int, SavedOutfitSlot> slots, bool autoSwitchWithProtagonist)
        {
            int count = slots != null ? slots.Count : 0;
            if (count == 0 && !autoSwitchWithProtagonist) return string.Empty;
            var sb = new StringBuilder(count * 140 + 20);
            if (autoSwitchWithProtagonist)
            {
                sb.AppendLine("auto_protag=1");
            }
            if (slots != null)
            {
                for (int idx = 1; idx <= SavedOutfitSlot.MaxSlots; idx++)
                {
                    if (!slots.TryGetValue(idx, out SavedOutfitSlot s) || s == null) continue;
                    sb.Append("slot=").Append(idx.ToString(CultureInfo.InvariantCulture))
                      .Append(";g=").Append(s.Gender.ToString(CultureInfo.InvariantCulture));
                    for (int c = 0; c < SavedOutfitSlot.ComponentCount; c++)
                    {
                        sb.Append(";c").Append(c).Append('=').Append(s.CompDraw[c]).Append(',').Append(s.CompTex[c]);
                    }
                    for (int p = 0; p < SavedOutfitSlot.PropCount; p++)
                    {
                        sb.Append(";p").Append(p).Append('=').Append(s.PropDraw[p]).Append(',').Append(s.PropTex[p]);
                    }
                    sb.AppendLine();
                }
            }
            return sb.ToString();
        }

        public static Dictionary<int, SavedOutfitSlot> Deserialize(string text)
        {
            return Deserialize(text, out _);
        }

        public static Dictionary<int, SavedOutfitSlot> Deserialize(string text, out bool autoSwitchWithProtagonist)
        {
            autoSwitchWithProtagonist = false;
            var result = new Dictionary<int, SavedOutfitSlot>();
            if (string.IsNullOrWhiteSpace(text)) return result;

            string[] lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string trimmed = lines[i].Trim();
                if (trimmed.StartsWith("auto_protag=", StringComparison.OrdinalIgnoreCase))
                {
                    string val = trimmed.Substring("auto_protag=".Length).Trim();
                    autoSwitchWithProtagonist = val == "1" || string.Equals(val, "true", StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                if (TryParseLine(trimmed, out SavedOutfitSlot slot))
                {
                    result[slot.SlotIndex] = slot;
                }
            }
            return result;
        }

        private static bool TryParseLine(string line, out SavedOutfitSlot slot)
        {
            slot = null;
            if (string.IsNullOrWhiteSpace(line)) return false;

            var s = new SavedOutfitSlot();
            string[] parts = line.Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                int eq = parts[i].IndexOf('=');
                if (eq <= 0) continue;
                string k = parts[i].Substring(0, eq);
                string v = parts[i].Substring(eq + 1);
                if (k == "slot" && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx))
                {
                    s.SlotIndex = idx;
                }
                else if (k == "g" && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int g))
                {
                    s.Gender = g == 1 ? 1 : 0;
                }
                else if (k.Length >= 2 && (k[0] == 'c' || k[0] == 'p') &&
                         int.TryParse(k.Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int num))
                {
                    string[] pair = v.Split(',');
                    if (pair.Length == 2 &&
                        int.TryParse(pair[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int d) &&
                        int.TryParse(pair[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int t))
                    {
                        if (k[0] == 'c' && num >= 0 && num < SavedOutfitSlot.ComponentCount)
                        {
                            s.CompDraw[num] = Math.Max(0, d);
                            s.CompTex[num] = Math.Max(0, t);
                        }
                        else if (k[0] == 'p' && num >= 0 && num < SavedOutfitSlot.PropCount)
                        {
                            s.PropDraw[num] = Math.Max(-1, d);
                            s.PropTex[num] = Math.Max(0, t);
                        }
                    }
                }
            }

            if (s.SlotIndex < 1 || s.SlotIndex > SavedOutfitSlot.MaxSlots) return false;
            slot = s;
            return true;
        }
    }
}
