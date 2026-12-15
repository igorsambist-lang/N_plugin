using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace NPlugin.Core.Parametrization;

public interface IFormulaContext
{
    bool TryGetValue(string reference, out object value);
    object GetCellValue(string address);
}

public sealed class FormulaEvaluationSettings
{
    public double Tolerance { get; set; } = 0.000001;
    public bool CaseSensitive { get; set; }
    public CultureInfo Culture { get; set; } = CultureInfo.CurrentCulture;
}

public static class FormulaEvaluator
{
    public static object Evaluate(string expression, IFormulaContext context, FormulaEvaluationSettings settings = null)
    {
        if (context == null)
            throw new ArgumentNullException(nameof(context));
        var parser = new Parser(expression ?? "", context, settings ?? new FormulaEvaluationSettings());
        var node = parser.Parse();
        return node.Evaluate();
    }

    private abstract class Node
    {
        public abstract object Evaluate();
    }

    private sealed class LiteralNode : Node
    {
        private readonly object _value;
        public LiteralNode(object value) => _value = value;
        public override object Evaluate() => _value;
    }

    private sealed class ReferenceNode : Node
    {
        private readonly IFormulaContext _context;
        private readonly string _reference;
        public ReferenceNode(IFormulaContext context, string reference)
        {
            _context = context;
            _reference = reference;
        }

        public override object Evaluate()
        {
            if (!_context.TryGetValue(_reference, out var value))
                throw new FormatException("Параметр не найден: " + _reference);
            return value;
        }
    }

    private sealed class UnaryNode : Node
    {
        private readonly string _operator;
        private readonly Node _operand;
        public UnaryNode(string op, Node operand)
        {
            _operator = op;
            _operand = operand;
        }

        public override object Evaluate()
        {
            if (_operator == "!")
                return !Conversion.ToBool(_operand.Evaluate());
            var value = Conversion.ToDouble(_operand.Evaluate());
            return _operator == "-" ? -value : value;
        }
    }

    private sealed class BinaryNode : Node
    {
        private readonly string _operator;
        private readonly Node _left;
        private readonly Node _right;
        private readonly FormulaEvaluationSettings _settings;

        public BinaryNode(string op, Node left, Node right, FormulaEvaluationSettings settings)
        {
            _operator = op;
            _left = left;
            _right = right;
            _settings = settings;
        }

        public override object Evaluate()
        {
            if (_operator == "&&")
                return Conversion.ToBool(_left.Evaluate()) && Conversion.ToBool(_right.Evaluate());
            if (_operator == "||")
                return Conversion.ToBool(_left.Evaluate()) || Conversion.ToBool(_right.Evaluate());

            var left = _left.Evaluate();
            var right = _right.Evaluate();
            switch (_operator)
            {
                case "+":
                    if (left is string || right is string)
                        return Conversion.ToString(left, _settings.Culture) + Conversion.ToString(right, _settings.Culture);
                    return Conversion.ToDouble(left) + Conversion.ToDouble(right);
                case "-": return Conversion.ToDouble(left) - Conversion.ToDouble(right);
                case "*": return Conversion.ToDouble(left) * Conversion.ToDouble(right);
                case "/":
                    var denominator = Conversion.ToDouble(right);
                    if (Math.Abs(denominator) < double.Epsilon)
                        throw new DivideByZeroException("Деление на ноль в формуле.");
                    return Conversion.ToDouble(left) / denominator;
                case "%": return Conversion.ToDouble(left) % Conversion.ToDouble(right);
                case "^": return Math.Pow(Conversion.ToDouble(left), Conversion.ToDouble(right));
                case "=":
                case "==": return Compare(left, right, _settings) == 0;
                case "!=":
                case "<>": return Compare(left, right, _settings) != 0;
                case ">": return Compare(left, right, _settings) > 0;
                case ">=": return Compare(left, right, _settings) >= 0;
                case "<": return Compare(left, right, _settings) < 0;
                case "<=": return Compare(left, right, _settings) <= 0;
                default: throw new FormatException("Неизвестный оператор: " + _operator);
            }
        }
    }

    private sealed class FunctionNode : Node
    {
        private readonly string _name;
        private readonly List<Node> _arguments;
        private readonly IFormulaContext _context;
        private readonly FormulaEvaluationSettings _settings;

        public FunctionNode(string name, List<Node> arguments, IFormulaContext context, FormulaEvaluationSettings settings)
        {
            _name = name.ToUpperInvariant();
            _arguments = arguments;
            _context = context;
            _settings = settings;
        }

        public override object Evaluate()
        {
            if (_name == "IF")
            {
                RequireArguments(3, 3);
                return Conversion.ToBool(_arguments[0].Evaluate())
                    ? _arguments[1].Evaluate()
                    : _arguments[2].Evaluate();
            }

            if (_name == "AND")
            {
                RequireArguments(1, int.MaxValue);
                foreach (var argument in _arguments)
                    if (!Conversion.ToBool(argument.Evaluate()))
                        return false;
                return true;
            }

            if (_name == "OR")
            {
                RequireArguments(1, int.MaxValue);
                foreach (var argument in _arguments)
                    if (Conversion.ToBool(argument.Evaluate()))
                        return true;
                return false;
            }

            var values = _arguments.Select(a => a.Evaluate()).ToArray();
            switch (_name)
            {
                case "NOT": RequireArguments(1, 1); return !Conversion.ToBool(values[0]);
                case "ABS": RequireArguments(1, 1); return Math.Abs(Conversion.ToDouble(values[0]));
                case "ROUND": RequireArguments(1, 2); return Math.Round(Conversion.ToDouble(values[0]), values.Length == 2 ? (int)Conversion.ToDouble(values[1]) : 0, MidpointRounding.AwayFromZero);
                case "ROUNDUP": RequireArguments(1, 2); return RoundAway(values, true);
                case "ROUNDDOWN": RequireArguments(1, 2); return RoundAway(values, false);
                case "INT": RequireArguments(1, 1); return Math.Truncate(Conversion.ToDouble(values[0]));
                case "SQRT": RequireArguments(1, 1); return Math.Sqrt(Conversion.ToDouble(values[0]));
                case "MIN": RequireArguments(1, int.MaxValue); return values.Min(Conversion.ToDouble);
                case "MAX": RequireArguments(1, int.MaxValue); return values.Max(Conversion.ToDouble);
                case "SUM": RequireArguments(1, int.MaxValue); return values.Sum(Conversion.ToDouble);
                case "CONCAT": return string.Concat(values.Select(v => Conversion.ToString(v, _settings.Culture)));
                case "JOIN":
                case "TEXTJOIN":
                    RequireArguments(1, int.MaxValue);
                    var separator = Conversion.ToString(values[0], _settings.Culture);
                    return string.Join(separator, values.Skip(1).Select(v => Conversion.ToString(v, _settings.Culture)));
                case "REPLACE":
                    RequireArguments(3, 3);
                    return Conversion.ToString(values[0], _settings.Culture).Replace(
                        Conversion.ToString(values[1], _settings.Culture), Conversion.ToString(values[2], _settings.Culture));
                case "FORMAT":
                    RequireArguments(2, 2);
                    if (values[0] is IFormattable formattable)
                        return formattable.ToString(Conversion.ToString(values[1], _settings.Culture), _settings.Culture);
                    return Conversion.ToString(values[0], _settings.Culture);
                case "UPPER": RequireArguments(1, 1); return Conversion.ToString(values[0], _settings.Culture).ToUpper(_settings.Culture);
                case "LOWER": RequireArguments(1, 1); return Conversion.ToString(values[0], _settings.Culture).ToLower(_settings.Culture);
                case "TRIM": RequireArguments(1, 1); return Conversion.ToString(values[0], _settings.Culture).Trim();
                case "LEN": RequireArguments(1, 1); return (double)Conversion.ToString(values[0], _settings.Culture).Length;
                case "LEFT": RequireArguments(2, 2); return LeftRight(values, true);
                case "RIGHT": RequireArguments(2, 2); return LeftRight(values, false);
                case "MID":
                    RequireArguments(3, 3);
                    var text = Conversion.ToString(values[0], _settings.Culture);
                    var start = Math.Max(0, (int)Conversion.ToDouble(values[1]) - 1);
                    var length = Math.Max(0, (int)Conversion.ToDouble(values[2]));
                    return start >= text.Length ? "" : text.Substring(start, Math.Min(length, text.Length - start));
                case "STRINDEX":
                    RequireArguments(2, 2);
                    return (double)(Conversion.ToString(values[0], _settings.Culture).IndexOf(
                        Conversion.ToString(values[1], _settings.Culture),
                        _settings.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase) + 1);
                case "VALUE": RequireArguments(1, 1); return Conversion.ToDouble(values[0]);
                case "VALUESTR": RequireArguments(1, 1); return Conversion.ToString(values[0], _settings.Culture);
                case "EINDEX":
                    RequireArguments(2, 2);
                    var items = Conversion.ToString(values[0], _settings.Culture).Split(';');
                    var index = (int)Conversion.ToDouble(values[1]);
                    return index > 0 && index <= items.Length ? items[index - 1].Trim() : "";
                case "CV": RequireArguments(1, 1); return _context.GetCellValue(Conversion.ToString(values[0], _settings.Culture));
                case "TRUE": RequireArguments(0, 0); return true;
                case "FALSE": RequireArguments(0, 0); return false;
                default: throw new FormatException("Неизвестная функция: " + _name);
            }
        }

        private object RoundAway(object[] values, bool awayFromZero)
        {
            var digits = values.Length == 2 ? (int)Conversion.ToDouble(values[1]) : 0;
            var factor = Math.Pow(10, digits);
            var value = Conversion.ToDouble(values[0]) * factor;
            return (awayFromZero ? Math.Sign(value) * Math.Ceiling(Math.Abs(value)) : Math.Truncate(value)) / factor;
        }

        private object LeftRight(object[] values, bool left)
        {
            var text = Conversion.ToString(values[0], _settings.Culture);
            var length = Math.Max(0, Math.Min(text.Length, (int)Conversion.ToDouble(values[1])));
            return left ? text.Substring(0, length) : text.Substring(text.Length - length);
        }

        private void RequireArguments(int minimum, int maximum)
        {
            if (_arguments.Count < minimum || _arguments.Count > maximum)
                throw new FormatException("Неверное число аргументов функции " + _name);
        }
    }

    private static int Compare(object left, object right, FormulaEvaluationSettings settings)
    {
        if (Conversion.TryToDouble(left, out var a) && Conversion.TryToDouble(right, out var b))
        {
            if (Math.Abs(a - b) <= settings.Tolerance)
                return 0;
            return a.CompareTo(b);
        }

        return string.Compare(Conversion.ToString(left, settings.Culture), Conversion.ToString(right, settings.Culture),
            !settings.CaseSensitive, settings.Culture);
    }

    private static class Conversion
    {
        public static bool TryToDouble(object value, out double result)
        {
            if (value is double d) { result = d; return true; }
            if (value is float f) { result = f; return true; }
            if (value is int i) { result = i; return true; }
            if (value is long l) { result = l; return true; }
            if (value is decimal m) { result = (double)m; return true; }
            if (value is bool b) { result = b ? 1 : 0; return true; }
            if (value == null) { result = 0; return false; }
            var text = value.ToString().Trim().Replace(',', '.');
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out result);
        }

        public static double ToDouble(object value)
        {
            if (TryToDouble(value, out var result))
                return result;
            throw new FormatException("Значение не является числом: " + ToString(value, CultureInfo.CurrentCulture));
        }

        public static bool ToBool(object value)
        {
            if (value is bool b) return b;
            if (TryToDouble(value, out var number)) return Math.Abs(number) > double.Epsilon;
            var text = ToString(value, CultureInfo.CurrentCulture).Trim();
            if (text.Equals("true", StringComparison.OrdinalIgnoreCase) || text.Equals("да", StringComparison.OrdinalIgnoreCase)) return true;
            if (text.Equals("false", StringComparison.OrdinalIgnoreCase) || text.Equals("нет", StringComparison.OrdinalIgnoreCase) || text.Length == 0) return false;
            throw new FormatException("Значение не является логическим: " + text);
        }

        public static string ToString(object value, CultureInfo culture)
        {
            if (value == null) return "";
            if (value is string text) return text;
            if (value is bool b) return b ? "True" : "False";
            if (value is IFormattable formattable) return formattable.ToString(null, culture);
            return value.ToString() ?? "";
        }
    }

    private sealed class Parser
    {
        private readonly string _text;
        private readonly IFormulaContext _context;
        private readonly FormulaEvaluationSettings _settings;
        private int _position;

        public Parser(string text, IFormulaContext context, FormulaEvaluationSettings settings)
        {
            _text = text;
            _context = context;
            _settings = settings;
        }

        public Node Parse()
        {
            var result = ParseOr();
            SkipWhitespace();
            if (_position != _text.Length)
                throw Error("Неожиданный символ");
            return result;
        }

        private Node ParseOr() => ParseBinary(ParseAnd, new[] { "||", "OR" });
        private Node ParseAnd() => ParseBinary(ParseComparison, new[] { "&&", "AND" });

        private Node ParseComparison()
        {
            var left = ParseAdditive();
            while (true)
            {
                SkipWhitespace();
                var op = ReadOperator("==", "!=", "<>", ">=", "<=", "=", ">", "<");
                if (op == null) return left;
                left = new BinaryNode(op, left, ParseAdditive(), _settings);
            }
        }

        private Node ParseAdditive()
        {
            var left = ParseMultiplicative();
            while (true)
            {
                SkipWhitespace();
                var op = ReadOperator("+", "-");
                if (op == null) return left;
                left = new BinaryNode(op, left, ParseMultiplicative(), _settings);
            }
        }

        private Node ParseMultiplicative()
        {
            var left = ParsePower();
            while (true)
            {
                SkipWhitespace();
                var op = ReadOperator("*", "/", "%");
                if (op == null) return left;
                left = new BinaryNode(op, left, ParsePower(), _settings);
            }
        }

        private Node ParsePower()
        {
            var left = ParseUnary();
            SkipWhitespace();
            if (ReadOperator("^") == null)
                return left;
            return new BinaryNode("^", left, ParsePower(), _settings);
        }

        private Node ParseUnary()
        {
            SkipWhitespace();
            var op = ReadOperator("!", "+", "-");
            return op == null ? ParsePrimary() : new UnaryNode(op, ParseUnary());
        }

        private Node ParsePrimary()
        {
            SkipWhitespace();
            if (_position >= _text.Length)
                throw Error("Неожиданный конец формулы");

            if (Match('('))
            {
                var node = ParseOr();
                SkipWhitespace();
                Expect(')');
                return node;
            }

            if (_text[_position] == '\'' || _text[_position] == '"')
                return new LiteralNode(ReadString());

            if (_text[_position] == '[' || _text[_position] == '$' || _text[_position] == '@')
                return new ReferenceNode(_context, ReadReference());

            if (char.IsDigit(_text[_position]) || _text[_position] == '.')
                return new LiteralNode(ReadNumber());

            if (IsIdentifierStart(_text[_position]))
            {
                var identifier = ReadIdentifier();
                SkipWhitespace();
                if (Match('('))
                {
                    var arguments = new List<Node>();
                    SkipWhitespace();
                    if (!Match(')'))
                    {
                        do
                        {
                            arguments.Add(ParseOr());
                            SkipWhitespace();
                        } while (Match(','));
                        Expect(')');
                    }
                    return new FunctionNode(identifier, arguments, _context, _settings);
                }

                if (identifier.Equals("true", StringComparison.OrdinalIgnoreCase) || identifier.Equals("да", StringComparison.OrdinalIgnoreCase))
                    return new LiteralNode(true);
                if (identifier.Equals("false", StringComparison.OrdinalIgnoreCase) || identifier.Equals("нет", StringComparison.OrdinalIgnoreCase))
                    return new LiteralNode(false);
                if (identifier.Equals("null", StringComparison.OrdinalIgnoreCase) || identifier.Equals("empty", StringComparison.OrdinalIgnoreCase))
                    return new LiteralNode("");
                return new LiteralNode(identifier);
            }

            throw Error("Неожиданный символ");
        }

        private Node ParseBinary(Func<Node> next, string[] operators)
        {
            var left = next();
            while (true)
            {
                SkipWhitespace();
                var op = ReadOperator(operators);
                if (op == null) return left;
                op = op == "AND" ? "&&" : op == "OR" ? "||" : op;
                left = new BinaryNode(op, left, next(), _settings);
            }
        }

        private string ReadReference()
        {
            var prefix = "";
            if (_text[_position] == '$' || _text[_position] == '@')
                prefix = _text[_position++].ToString();
            Expect('[');
            var builder = new StringBuilder(prefix);
            builder.Append('[');
            var depth = 1;
            while (_position < _text.Length && depth > 0)
            {
                var c = _text[_position++];
                if (c == '[') depth++;
                if (c == ']') depth--;
                builder.Append(c);
            }
            if (depth != 0)
                throw Error("Не закрыта ссылка на параметр");
            return builder.ToString();
        }

        private string ReadString()
        {
            var quote = _text[_position++];
            var result = new StringBuilder();
            while (_position < _text.Length)
            {
                var c = _text[_position++];
                if (c == quote)
                {
                    if (_position < _text.Length && _text[_position] == quote)
                    {
                        _position++;
                        result.Append(quote);
                        continue;
                    }
                    return result.ToString();
                }
                if (c == '\\' && _position < _text.Length)
                {
                    var escaped = _text[_position++];
                    result.Append(escaped == 'n' ? '\n' : escaped == 'r' ? '\r' : escaped == 't' ? '\t' : escaped);
                }
                else result.Append(c);
            }
            throw Error("Не закрыта строка");
        }

        private double ReadNumber()
        {
            var start = _position;
            while (_position < _text.Length && (char.IsDigit(_text[_position]) || _text[_position] == '.'))
                _position++;
            if (_position < _text.Length && (_text[_position] == 'e' || _text[_position] == 'E'))
            {
                _position++;
                if (_position < _text.Length && (_text[_position] == '+' || _text[_position] == '-')) _position++;
                while (_position < _text.Length && char.IsDigit(_text[_position])) _position++;
            }
            var text = _text.Substring(start, _position - start).Replace(',', '.');
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                throw Error("Неверное число");
            return value;
        }

        private string ReadIdentifier()
        {
            var start = _position++;
            while (_position < _text.Length && IsIdentifierPart(_text[_position])) _position++;
            return _text.Substring(start, _position - start);
        }

        private string ReadOperator(params string[] operators)
        {
            foreach (var op in operators)
            {
                if (_position + op.Length > _text.Length)
                    continue;
                if (string.Compare(_text, _position, op, 0, op.Length, StringComparison.OrdinalIgnoreCase) != 0)
                    continue;
                if ((op == "AND" || op == "OR") && _position + op.Length < _text.Length && IsIdentifierPart(_text[_position + op.Length]))
                    continue;
                _position += op.Length;
                return op;
            }
            return null;
        }

        private bool Match(char c)
        {
            if (_position >= _text.Length || _text[_position] != c) return false;
            _position++;
            return true;
        }

        private void Expect(char c)
        {
            if (!Match(c)) throw Error("Ожидается символ '" + c + "'");
        }

        private void SkipWhitespace()
        {
            while (_position < _text.Length && char.IsWhiteSpace(_text[_position])) _position++;
        }

        private static bool IsIdentifierStart(char c) => char.IsLetter(c) || c == '_';
        private static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c == '_';
        private FormatException Error(string message) => new FormatException(message + " (позиция " + (_position + 1) + ").");
    }
}
