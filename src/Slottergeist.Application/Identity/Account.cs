using System.Text.RegularExpressions;
using Slottergeist.Domain;
namespace Slottergeist.Application;

public interface IPhoneCodes
{
    Task Send(string phone);
    bool Valid(string phone, string code);
}
public interface IPhotos
{
    bool Exists(Guid id);
    void Delete(Guid id);
    Task<Guid> Save(Stream stream, long length, string mime);
}

public static class Account
{
    public static string Phone(string text)
    {
        var n = Regex.Replace(text ?? "", @"[\s()+-]", "");
        if (n.Length == 11 && n[0] == '8') n = "7" + n[1..];
        if (n.Length == 10) n = "7" + n;
        RuleError.Require(Regex.IsMatch(n, "^7[0-9]{10}$"), "Введите телефон в формате +7 и 10 цифр.");
        return "+" + n;
    }

    public static string Name(string value)
    {
        value = (value ?? "").Trim();
        RuleError.Require(value.Length is >= 3 and <= 120 && value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 2,
            "Укажите имя и фамилию.");
        return value;
    }
    public static string Slug(string name)
    {
        const string letters = "абвгдеёжзийклмнопрстуфхцчшщъыьэюя";
        string[] map = ["a", "b", "v", "g", "d", "e", "yo", "zh", "z", "i", "y", "k", "l", "m", "n", "o", "p", "r", "s", "t", "u", "f", "kh", "ts", "ch", "sh", "sch", "", "y", "", "e", "yu", "ya"];
        var s = string.Concat(name.ToLowerInvariant().Select(c => letters.Contains(c) ? map[letters.IndexOf(c)] : c.ToString()));
        s = Regex.Replace(s, "[^a-z0-9]+", "-").Trim('-');
        return s.Length == 0 ? "studio" : s[..Math.Min(52, s.Length)].TrimEnd('-');
    }
}
