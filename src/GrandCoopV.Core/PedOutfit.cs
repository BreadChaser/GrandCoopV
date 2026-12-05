using System.Globalization;

namespace GrandCoopV.Core
{
    public sealed class PedOutfit
    {
        public const int ComponentCount = 12;
        public const int PropCount = 5;

        public int ModelHash { get; }
        public int[] Draw { get; } = new int[ComponentCount];
        public int[] Tex { get; } = new int[ComponentCount];
        public int[] Pal { get; } = new int[ComponentCount];
        public int[] PropIdx { get; } = new int[PropCount];
        public int[] PropTex { get; } = new int[PropCount];

        private PedOutfit(int modelHash) { ModelHash = modelHash; }

        public static bool TryParse(int modelHash, string components, string props, out PedOutfit outfit)
        {
            outfit = null;
            string[] componentTuples = components?.Split(';');
            string[] propTuples = props?.Split(';');
            if (componentTuples?.Length != ComponentCount || propTuples?.Length != PropCount) return false;

            var parsed = new PedOutfit(modelHash);
            for (int i = 0; i < componentTuples.Length; i++)
            {
                string[] values = componentTuples[i].Split(',');
                if (values.Length != 3 || !TryParseInteger(values[0], out parsed.Draw[i]) ||
                    !TryParseInteger(values[1], out parsed.Tex[i]) || !TryParseInteger(values[2], out parsed.Pal[i]))
                    return false;
            }

            for (int i = 0; i < propTuples.Length; i++)
            {
                string[] values = propTuples[i].Split(',');
                if (values.Length != 2 || !TryParseInteger(values[0], out parsed.PropIdx[i]) ||
                    !TryParseInteger(values[1], out parsed.PropTex[i]))
                    return false;
            }

            outfit = parsed;
            return true;
        }

        public static bool ComponentChanged(int drawable, int texture, int palette,
            int desiredDrawable, int desiredTexture, int desiredPalette) =>
            drawable != desiredDrawable || texture != desiredTexture || palette != desiredPalette;

        private static bool TryParseInteger(string value, out int number)
        {
            number = 0;
            return value.IndexOf('\0') < 0 &&
                int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out number);
        }
    }
}
