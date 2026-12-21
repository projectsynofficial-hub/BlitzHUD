using System;
using System.Text.RegularExpressions;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace KingdomHeartsPlugin.UIElements.Party
{
    /// <summary>
    /// Which alliance (A, B or C) each of the game's two alliance lists is, and so which one you're in.
    /// Read off the game's own lists, so it's never assumed: if you're in B, the lists are A and C.
    /// If the letters can't be read, nothing is guessed (captions just say ALLIANCE).
    /// </summary>
    public static unsafe class AllianceLetters
    {
        private static readonly string[] Lists = { "_AllianceList1", "_AllianceList2" };
        private static readonly Regex Letter = new(@"^\s*(?:Alliance\s*)?([A-F])\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly char?[] Found = new char?[2];
        private static DateTime next = DateTime.MinValue;

        /// <summary>The letter of list 0 or 1, if the game shows it.</summary>
        public static char? Of(int list) { Update(); return Found[list]; }

        /// <summary>Your own alliance: the one of A/B/C that neither list shows. Null outside alliance raids or if unsure.</summary>
        public static char? Mine
        {
            get
            {
                Update();
                if (Found[0] is not char a || Found[1] is not char b || a == b) return null;
                foreach (var c in "ABC")
                    if (c != a && c != b) return c;
                return null;
            }
        }

        public static void Update()
        {
            if (DateTime.UtcNow < next) return;
            next = DateTime.UtcNow.AddSeconds(1);
            for (var i = 0; i < 2; i++)
            {
                Found[i] = null;
                try
                {
                    var a = (AtkUnitBase*)KingdomHeartsPlugin.Gui.GetAddonByName(Lists[i], 1).Address;
                    if (a == null || !a->IsVisible) continue;
                    Found[i] = Scan(&a->UldManager, 0);
                }
                catch
                {
                    Found[i] = null;
                }
            }
        }

        // the letter is a small text in the list's header; look through the list and its parts
        private static char? Scan(AtkUldManager* m, int depth)
        {
            if (m == null || depth > 2) return null;
            for (var i = 0; i < m->NodeListCount; i++)
            {
                var n = m->NodeList[i];
                if (n == null) continue;
                if (n->Type == NodeType.Text)
                {
                    var t = Dalamud.Memory.MemoryHelper.ReadSeString(&((AtkTextNode*)n)->NodeText).TextValue;
                    var mm = Letter.Match(t);
                    if (mm.Success) return char.ToUpperInvariant(mm.Groups[1].Value[0]);
                }
                else if ((ushort)n->Type >= 1000)
                {
                    var comp = ((AtkComponentNode*)n)->Component;
                    if (comp != null && Scan(&comp->UldManager, depth + 1) is char c) return c;
                }
            }
            return null;
        }
    }
}
