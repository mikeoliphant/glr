using System.Text;

namespace GLR
{
    /// <summary>
    /// Upper and lower case, and normal forms, of text as Unicode numbers. .NET only changes one character into one other, so those
    /// that become several are here.
    /// </summary>
    internal static class GlkCase
    {
        // from Unicode's SpecialCasing.txt, those that don't follow from how a character is composed: what it is in upper case and as the
        // first letter of a title
        private static readonly Dictionary<int, (string Upper, string Title)> Special = new()
        {
            [0x00DF] = ("SS", "Ss"),
            [0x0149] = ("\u02BCN", "\u02BCN"),
            [0x0587] = ("\u0535\u0552", "\u0535\u0582"),
            [0x1E9A] = ("A\u02BE", "A\u02BE"),
            [0xFB00] = ("FF", "Ff"),
            [0xFB01] = ("FI", "Fi"),
            [0xFB02] = ("FL", "Fl"),
            [0xFB03] = ("FFI", "Ffi"),
            [0xFB04] = ("FFL", "Ffl"),
            [0xFB05] = ("ST", "St"),
            [0xFB06] = ("ST", "St"),
        };

        /// <summary>Upper or lower case for a character of Latin-1, if that is in Latin-1 too.</summary>
        public static uint Change(uint character, bool isUpper)
        {
            if (character > byte.MaxValue)
            {
                return character;
            }

            char changed = isUpper ? char.ToUpperInvariant((char)character) : char.ToLowerInvariant((char)character);

            return changed <= byte.MaxValue ? changed : character;
        }

        public static uint[] ToLower(uint[] text) => Change(text, character => character == 0x0130
            ? "i\u0307"
            : Rune.ToLowerInvariant(new Rune(character)).ToString());

        public static uint[] ToUpper(uint[] text) => Change(text, ToUpper);

        /// <summary>The first letter in title case, and the rest in lower case or as it is.</summary>
        public static uint[] ToTitle(uint[] text, bool lowersRest)
        {
            if (text.Length == 0)
            {
                return text;
            }

            uint[] first = Change(text[..1], ToTitle);
            uint[] rest = lowersRest ? ToLower(text[1..]) : text[1..];

            return [.. first, .. rest];
        }

        public static uint[] Normalize(uint[] text, NormalizationForm form)
        {
            StringBuilder builder = new();

            foreach (uint character in text)
            {
                builder.Append(Rune.IsValid(character) ? new Rune(character) : Rune.ReplacementChar);
            }

            return ToNumbers(builder.ToString().Normalize(form));
        }

        public static uint[] ToNumbers(string text) => text.EnumerateRunes().Select(rune => (uint)rune.Value).ToArray();

        private static string ToTitle(int character) => character switch
        {
            // letters that are two in one, with a form of their own for this
            >= 0x01C4 and <= 0x01C6 => "\u01C5",
            >= 0x01C7 and <= 0x01C9 => "\u01C8",
            >= 0x01CA and <= 0x01CC => "\u01CB",
            >= 0x01F1 and <= 0x01F3 => "\u01F2",
            _ when Special.TryGetValue(character, out var special) => special.Title,
            _ => ToSimpleUpper(character),
        };

        private static string ToUpper(int character)
        {
            // the small iota below a Greek letter, which becomes a letter of its own
            const string IotaBelow = "\u0345";
            const string Iota = "\u0399";

            if (Special.TryGetValue(character, out var special))
            {
                return special.Upper;
            }

            string upper = ToSimpleUpper(character);
            string parts = upper.Normalize(NormalizationForm.FormD);

            return parts.Contains(IotaBelow)
                ? parts.Replace(IotaBelow, "").Normalize(NormalizationForm.FormC) + Iota
                : upper;
        }

        /// <summary>Upper case, with accents after the letter if there's no single character for it.</summary>
        private static string ToSimpleUpper(int character)
        {
            Rune rune = new(character);
            Rune upper = Rune.ToUpperInvariant(rune);

            if (upper != rune || !Rune.IsLower(rune))
            {
                return upper.ToString();
            }

            return rune.ToString().Normalize(NormalizationForm.FormD).ToUpperInvariant();
        }

        private static uint[] Change(uint[] text, Func<int, string> change)
        {
            List<uint> changed = [];

            foreach (uint character in text)
            {
                if (Rune.IsValid(character))
                {
                    changed.AddRange(ToNumbers(change((int)character)));
                }
                else
                {
                    changed.Add(character);
                }
            }

            return changed.ToArray();
        }
    }
}
