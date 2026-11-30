using System;
using System.Globalization;

namespace GrandCoopV.Protocol
{
    public static class SafeArgs
    {
        public static bool TryGetString(object[] args, int index, out string value, int maxLength = 8192)
        {
            value = string.Empty;
            if (args == null || index < 0 || index >= args.Length) return false;
            string s = args[index] as string;
            if (s == null) return false;
            if (s.Length > maxLength) return false;
            value = s;
            return true;
        }

        public static bool TryGetInt(object[] args, int index, out int value, int min = int.MinValue, int max = int.MaxValue)
        {
            value = 0;
            if (args == null || index < 0 || index >= args.Length || args[index] == null) return false;
            try
            {
                int parsed = Convert.ToInt32(args[index], CultureInfo.InvariantCulture);
                if (parsed < min || parsed > max) return false;
                value = parsed;
                return true;
            }
            catch (FormatException) { return false; }
            catch (InvalidCastException) { return false; }
            catch (OverflowException) { return false; }
        }

        public static bool TryGetLong(object[] args, int index, out long value, long min = long.MinValue, long max = long.MaxValue)
        {
            value = 0L;
            if (args == null || index < 0 || index >= args.Length || args[index] == null) return false;
            try
            {
                long parsed = Convert.ToInt64(args[index], CultureInfo.InvariantCulture);
                if (parsed < min || parsed > max) return false;
                value = parsed;
                return true;
            }
            catch (FormatException) { return false; }
            catch (InvalidCastException) { return false; }
            catch (OverflowException) { return false; }
        }

        public static bool TryGetFloat(object[] args, int index, out float value, float min = -1e7f, float max = 1e7f)
        {
            value = 0f;
            if (args == null || index < 0 || index >= args.Length || args[index] == null) return false;
            try
            {
                float parsed = Convert.ToSingle(args[index], CultureInfo.InvariantCulture);
                if (float.IsNaN(parsed) || float.IsInfinity(parsed) || parsed < min || parsed > max) return false;
                value = parsed;
                return true;
            }
            catch (FormatException) { return false; }
            catch (InvalidCastException) { return false; }
            catch (OverflowException) { return false; }
        }

        public static bool TryGetBool(object[] args, int index, out bool value)
        {
            value = false;
            if (args == null || index < 0 || index >= args.Length || args[index] == null) return false;
            try
            {
                value = Convert.ToBoolean(args[index], CultureInfo.InvariantCulture);
                return true;
            }
            catch (FormatException) { return false; }
            catch (InvalidCastException) { return false; }
        }
    }
}
