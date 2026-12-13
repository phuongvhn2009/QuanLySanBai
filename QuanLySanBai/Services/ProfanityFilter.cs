using System.Text;
using System.Text.RegularExpressions;

namespace QuanLySanBai.Services;

/// <summary>
/// Bộ lọc phát hiện từ ngữ thô tục, lăng mạ (tiếng Việt có/không dấu, tiếng Anh và các biến thể lách luật).
/// Đối chiếu theo ranh giới từ đầy đủ dấu Unicode để tránh chặn nhầm từ hợp lệ (vd: "buổi tối", "cực kỳ", "nước lon", "cho thuê").
/// </summary>
public static partial class ProfanityFilter
{
    private static readonly string[] SingleWordBlacklist =
    [
        // Tiếng Việt thô tục / xúc phạm (có dấu hoặc viết tắt không dấu đặc thù)
        "địt", "lồn", "cặc", "buồi", "dái", "đéo", "đĩ", "đỉ", "đụ", "nứng", "ngu",
        "đm", "đcm", "đkm", "dm", "dmm", "dcm", "dkm", "dkmm", "vcl", "vkl", "cmm", "clmm",
        "ditme", "duma", "dume", "cứt",

        // Tiếng Anh thô tục
        "fuck", "fucking", "fucked", "fucker", "motherfucker",
        "shit", "bullshit", "bitch", "bitches", "asshole",
        "bastard", "dick", "cock", "pussy", "cunt",
        "slut", "whore", "faggot", "stfu"
    ];

    private static readonly string[] PhraseBlacklist =
    [
        // Cụm từ lăng mạ tiếng Việt có dấu
        "óc chó", "chó chết", "chó đẻ", "đồ chó", "thằng chó", "con chó", "chó má",
        "súc vật", "mất dạy", "vô học", "khốn nạn", "đồ khốn", "thằng khốn", "con khốn",
        "con đĩ", "đĩ điếm", "rác rưởi", "cút xéo", "cút mẹ", "câm mồm", "im mồm", "ngậm mồm",
        "tổ sư", "bố mày", "mẹ mày", "con mẹ", "địt mẹ", "đụ mẹ", "đù má", "đụ má", "địt cụ", "ăn cứt", "húp cứt",

        // Cụm từ lăng mạ tiếng Việt không dấu không trùng từ phổ thông
        "oc cho", "cho chet", "cho de", "do cho", "thang cho", "con cho",
        "suc vat", "mat day", "vo hoc", "khon nan", "do khon", "thang khon",
        "rac ruoi", "cut xeo", "cam mom", "im mom", "ngam mom",
        "dit me", "du ma", "du me", "dit cu", "an cut"
    ];

    private static readonly Regex BlacklistRegex = BuildBlacklistRegex();

    private static Regex BuildBlacklistRegex()
    {
        var singleParts = SingleWordBlacklist.Select(Regex.Escape);
        var phraseParts = PhraseBlacklist.Select(p =>
            string.Join(@"\s+", p.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape)));
        var combined = string.Join("|", singleParts.Concat(phraseParts));
        return new Regex(
            $@"(?<![\p{{L}}\p{{N}}])(?:{combined})(?![\p{{L}}\p{{N}}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    }

    public static bool ContainsProfanity(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var normalized = WhitespaceRegex().Replace(raw.Normalize(NormalizationForm.FormC).Trim(), " ");

        if (BlacklistRegex.IsMatch(normalized))
            return true;

        if (MaskedProfanityRegex().IsMatch(normalized))
            return true;

        // Khôi phục từ bị tách bằng ký tự đặc biệt (vd: đ.ị.t, d-m, f.u.c.k, v.c.l)
        var dePunctuated = PunctuatedLetterRunRegex().Replace(
            normalized,
            m => PunctuationSeparatorRegex().Replace(m.Value, string.Empty));
        if (!string.Equals(dePunctuated, normalized, StringComparison.Ordinal) && BlacklistRegex.IsMatch(dePunctuated))
            return true;

        // Khôi phục từ bị gõ cách từng chữ cái (vd: "f u c k", "đ ị t", "v c l", "d m")
        var deSpaced = SpacedSingleLettersRegex().Replace(
            dePunctuated,
            m => WhitespaceRegex().Replace(m.Value, string.Empty));
        if (!string.Equals(deSpaced, dePunctuated, StringComparison.Ordinal) && BlacklistRegex.IsMatch(deSpaced))
            return true;

        // Khôi phục ký tự leetspeak trong token có lẫn chữ + số/ký hiệu (vd: sh1t, b1tch, @sshole)
        var leetNormalized = MixedLeetTokenRegex().Replace(normalized, m => DecodeLeet(m.Value));
        if (!string.Equals(leetNormalized, normalized, StringComparison.Ordinal) && BlacklistRegex.IsMatch(leetNormalized))
            return true;

        return false;
    }

    private static string DecodeLeet(string token) => token
        .Replace('0', 'o')
        .Replace('1', 'i')
        .Replace('!', 'i')
        .Replace('3', 'e')
        .Replace('4', 'a')
        .Replace('@', 'a')
        .Replace('$', 's');

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"(?<![\p{L}\p{N}])(?:f[\*\._\-]?[u\*]+c?k(?:ing|er|ed)?|sh[\*!1]t|b[\*!1]tch(?:es)?|a[\*\$@]{2}hole|d[\*\._\-]?[\*!1]t|đ[\*\._\-]?[\*!1]t|đ\*+o|l\*+n|c\*+c|đ\*+m|d\*+m|v\*+l)(?![\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MaskedProfanityRegex();

    [GeneratedRegex(@"\p{L}(?:[.\-_*|/\\]+\p{L})+")]
    private static partial Regex PunctuatedLetterRunRegex();

    [GeneratedRegex(@"[.\-_*|/\\]+")]
    private static partial Regex PunctuationSeparatorRegex();

    [GeneratedRegex(@"(?<![\p{L}\p{N}])\p{L}(?:\s+\p{L}){1,12}(?![\p{L}\p{N}])")]
    private static partial Regex SpacedSingleLettersRegex();

    [GeneratedRegex(@"(?<![\p{L}\p{N}])(?=[\p{L}0134@$!]*\p{L})(?=[\p{L}0134@$!]*[0134@$!])[\p{L}0134@$!]{3,}(?![\p{L}\p{N}])")]
    private static partial Regex MixedLeetTokenRegex();
}

