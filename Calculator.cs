using System.Globalization;

namespace GlassIsland;

/// <summary>Считает выражения вида «(12 + 3) × 4 − 10 %». Числа десятичные, поэтому 0,1 + 0,2 даёт ровно 0,3.</summary>
public static class Calculator
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");

    /// <returns>Результат или понятная человеку причина, почему его нет.</returns>
    public static (decimal? Value, string Error) Evaluate(string text)
    {
        try
        {
            var parser = new Parser(text);
            return (parser.Run(), "");
        }
        catch (FormatException) { return (null, "Проверьте выражение"); }
        catch (DivideByZeroException) { return (null, "На ноль делить нельзя"); }
        catch (OverflowException) { return (null, "Слишком большое число"); }
    }

    /// <param name="grouped">Разделять тысячи пробелами: так удобнее читать.</param>
    public static string Format(decimal value, bool grouped)
    {
        // Двенадцать значащих знаков после запятой прячут хвост деления: 1 ÷ 3 × 3 показывает 1.
        int zeros = value == 0 || Math.Abs(value) >= 1 ? 0 : (int)-Math.Ceiling(Math.Log10((double)Math.Abs(value)));
        value = Math.Round(value, Math.Min(28, 12 + zeros), MidpointRounding.AwayFromZero);
        string digits = new('#', 28);
        return value.ToString((grouped ? "#,0." : "0.") + digits, Russian).Replace('-', '−');
    }

    private sealed class Parser(string source)
    {
        private readonly string _text = string.Concat(source.Where(c => !char.IsWhiteSpace(c)));
        private int _at;

        private char Peek => _at < _text.Length ? _text[_at] : '\0';

        public decimal Run()
        {
            decimal value = Sum();
            return _at == _text.Length ? value : throw new FormatException();
        }

        private decimal Sum()
        {
            var (value, _) = Product();
            while (Peek is '+' or '-' or '−')
            {
                bool plus = _text[_at++] == '+';
                var (right, percent) = Product();
                if (percent) right *= value; // 200 + 10 % это 220, как на обычном калькуляторе
                value = plus ? value + right : value - right;
            }
            return value;
        }

        /// <summary>Percent: слагаемое состоит из одних процентов, без умножения.</summary>
        private (decimal Value, bool Percent) Product()
        {
            var (value, percent) = Factor();
            while (Peek is '*' or '×' or '/' or '÷' or ':' or '(')
            {
                char sign = Peek;
                if (sign != '(') _at++; // 2(3 + 4) умножает и без знака
                var (right, _) = Factor();
                value = sign is '/' or '÷' or ':' ? value / right : value * right;
                percent = false;
            }
            return (value, percent);
        }

        private (decimal Value, bool Percent) Factor()
        {
            if (Peek is '-' or '−')
            {
                _at++;
                var (negated, share) = Factor();
                return (-negated, share);
            }
            decimal value;
            if (Peek == '(')
            {
                _at++;
                value = Sum();
                if (Peek == ')') _at++;
                else if (_at < _text.Length) throw new FormatException(); // незакрытая скобка в конце допустима
            }
            else value = Number();
            bool percent = false;
            for (; Peek == '%'; _at++) (value, percent) = (value / 100, true);
            return (value, percent);
        }

        private decimal Number()
        {
            int start = _at;
            while (char.IsAsciiDigit(Peek) || Peek is ',' or '.') _at++;
            return decimal.Parse(_text[start.._at].Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        }
    }
}
