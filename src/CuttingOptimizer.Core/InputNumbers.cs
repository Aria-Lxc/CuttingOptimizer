using System.Globalization;

namespace CuttingOptimizer.Core;

public sealed class InputException(string message) : Exception(message);

public static class InputNumbers
{
    // 逐位读取，避免 decimal 或浮点解析先把末尾的非零数字舍去。
    public static long ParseLength10(string? millimetres)
        => ParseLength(millimetres, false);

    public static long ParseKerf10(string? millimetres)
        => ParseLength(millimetres, true);

    private static long ParseLength(string? millimetres, bool allowZero)
    {
        var text = millimetres.AsSpan().Trim();
        int dot = text.IndexOf('.');
        var whole = dot < 0 ? text : text[..dot];
        var fraction = dot < 0 ? default : text[(dot + 1)..];
        if (!Digits(whole) || (dot >= 0 && !Digits(fraction)))
            throw new InputException("长度须为正数，单位 mm，小数点用英文句点。");
        if (fraction.Length > 1 && fraction[1..].ContainsAnyExcept('0'))
            throw new InputException("长度精度为 0.1 mm，不能舍入有效小数。");

        int tenth = fraction.IsEmpty ? 0 : fraction[0] - '0';
        if (!long.TryParse(whole, NumberStyles.None, CultureInfo.InvariantCulture, out long mm)
            || mm > (long.MaxValue - tenth) / 10)
            throw new InputException("长度超出定点范围。");
        long result = mm * 10 + tenth;
        if (result == 0 && !allowZero) throw new InputException("长度必须大于零。");
        return result;
    }

    public static long ParseQuantity(string? quantity)
    {
        var text = quantity.AsSpan().Trim();
        if (!Digits(text) || !long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long n) || n == 0)
            throw new InputException("数量须为范围内的正整数。");
        return n;
    }

    public static string FormatLength10(long length10)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length10);
        return FormattableString.Invariant($"{length10 / 10}.{length10 % 10}");
    }

    private static bool Digits(ReadOnlySpan<char> text) =>
        !text.IsEmpty && !text.ContainsAnyExceptInRange('0', '9');
}
