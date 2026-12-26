using System.Text;

namespace Screenshot.Translation;

/// <summary>
/// 轻量本地语种识别：先按文字体系判别中/日/韩/俄等，再用高频词与变音符号区分常见拉丁语言。
/// Lightweight local language identification: script detection for Chinese, Japanese, Korean, Russian and
/// friends first, then function words plus diacritics to separate common Latin-script languages.
/// 只用于选择默认目标语言与给必须显式源语言的线路提供源语言，不参与翻译结果校验。
/// </summary>
internal static class LanguageDetector
{
    private static readonly HashSet<char> TraditionalOnly =
    [
        '們', '這', '來', '時', '會', '說', '對', '個', '為', '國', '學', '語', '書', '車', '長', '門', '問', '間', '聞',
        '關', '體', '點', '麼', '樣', '讓', '還', '進', '過', '遠', '邊', '見', '覺', '親', '愛', '廣', '東', '臺', '灣',
        '萬', '與', '從', '兒', '兩', '內', '無', '開', '實', '現', '發', '經', '給', '買', '賣', '聽', '寫', '讀', '話',
        '誰', '嗎', '幾', '種', '頭', '風', '飛', '魚', '鳥', '馬', '龍', '歲', '醫', '藥', '電', '腦', '網', '線', '機',
        '場', '區', '園', '華', '麗', '豐', '農', '產', '業', '務', '員', '師', '傳', '統', '藝', '術', '樂', '劇', '隊',
        '賽', '運', '動', '練', '習', '題', '試', '驗', '證', '據', '錯', '誤', '譯', '詞', '句', '頁', '標', '準', '確',
        '認', '識', '記', '憶', '論', '評', '討', '設', '計', '劃', '畫', '圖', '檔', '案', '資', '訊', '軟', '硬', '系',
        '應', '該', '將', '軍', '戰', '爭', '勝', '負', '貴', '價', '錢', '銀', '鐵', '鋼', '陽', '陰', '雲', '雷', '雪',
        '霧', '韓', '歐', '亞', '際', '歡', '迎', '謝', '請', '幫', '助', '當', '雖', '畢', '終', '於', '結', '果', '愛',
        '誰', '裡', '著', '於', '與', '為', '這', '那', '嗎', '呢', '吧', '啊', '喔', '哦', '嗎', '無', '還', '只', '讓',
    ];

    private static readonly HashSet<char> SimplifiedOnly =
    [
        '们', '这', '来', '时', '会', '说', '对', '个', '为', '国', '学', '语', '书', '车', '长', '门', '问', '间', '闻',
        '关', '体', '点', '么', '样', '让', '还', '进', '过', '远', '边', '见', '觉', '亲', '爱', '广', '东', '台', '湾',
        '万', '与', '从', '儿', '两', '内', '无', '开', '实', '现', '发', '经', '给', '买', '卖', '听', '写', '读', '话',
        '谁', '吗', '几', '种', '头', '风', '飞', '鱼', '鸟', '马', '龙', '岁', '医', '药', '电', '脑', '网', '线', '机',
        '场', '区', '园', '华', '丽', '丰', '农', '产', '业', '务', '员', '师', '传', '统', '艺', '术', '乐', '剧', '队',
        '赛', '运', '动', '练', '习', '题', '试', '验', '证', '据', '错', '误', '译', '词', '句', '页', '标', '准', '确',
        '认', '识', '记', '忆', '论', '评', '讨', '设', '计', '划', '画', '图', '档', '案', '资', '讯', '软', '硬', '系',
        '应', '该', '将', '军', '战', '争', '胜', '负', '贵', '价', '钱', '银', '铁', '钢', '阳', '阴', '云', '雷', '雪',
        '雾', '韩', '欧', '亚', '际', '欢', '迎', '谢', '请', '帮', '助', '当', '虽', '毕', '终', '于', '结', '果', '爱',
        '里', '着', '于', '与', '为', '这', '那', '吗', '呢', '吧', '啊', '只',
    ];

    private static readonly (string Code, string[] Words)[] LatinLanguages =
    [
        ("en", ["the", "of", "to", "and", "a", "in", "is", "that", "it", "for", "you", "was", "on", "are", "with", "as",
            "this", "be", "have", "or", "by", "from", "at", "an", "not", "but", "they", "we", "he", "she", "his", "her",
            "will", "would", "can", "if", "when", "what", "which", "who", "how", "all", "their", "has", "had", "been", "i"]),
        ("es", ["el", "la", "los", "las", "de", "que", "y", "en", "es", "un", "una", "por", "para", "con", "no", "se",
            "del", "al", "como", "pero", "sus", "lo", "este", "esta", "entre", "cuando", "muy", "sin", "sobre", "también",
            "hay", "donde", "desde", "todo", "yo", "él", "ella", "eso", "qué", "más", "nos", "hasta"]),
        ("fr", ["le", "la", "les", "de", "des", "du", "un", "une", "et", "est", "en", "que", "qui", "dans", "pour", "pas",
            "sur", "au", "aux", "avec", "ce", "cette", "il", "elle", "ne", "se", "plus", "par", "son", "sa", "ses", "mais",
            "ou", "comme", "ont", "être", "vous", "nous", "je", "tu", "sont", "été", "leur", "leurs"]),
        ("de", ["der", "die", "das", "und", "ist", "nicht", "ein", "eine", "den", "dem", "des", "ich", "du", "er", "sie",
            "es", "wir", "ihr", "mit", "von", "zu", "auf", "für", "sich", "im", "war", "wie", "aber", "oder", "auch", "nach",
            "bei", "aus", "um", "werden", "wird", "sind", "haben", "wenn", "noch", "nur"]),
        ("pt", ["o", "a", "os", "as", "de", "que", "e", "do", "da", "dos", "das", "em", "um", "uma", "para", "com", "não",
            "por", "se", "na", "no", "nas", "nos", "como", "mas", "foi", "ao", "ele", "ela", "entre", "era", "sem", "mesmo",
            "aos", "ter", "seu", "sua", "ou", "ser", "quando", "muito", "você", "são"]),
        ("it", ["il", "lo", "la", "i", "gli", "le", "di", "che", "e", "un", "una", "per", "non", "con", "del", "della",
            "dei", "sono", "da", "in", "al", "a", "come", "ma", "più", "anche", "o", "se", "questo", "questa", "essere",
            "è", "si", "su", "nel", "nella", "gli"]),
        ("nl", ["de", "het", "een", "van", "en", "is", "dat", "niet", "op", "te", "met", "voor", "aan", "er", "maar", "om",
            "ook", "als", "dan", "uit", "bij", "door", "over", "tot", "heeft", "worden", "nog", "kan", "ik", "je", "hij",
            "zij", "we", "zijn", "was", "naar"]),
        ("id", ["yang", "dan", "di", "ini", "itu", "dengan", "untuk", "tidak", "dari", "dalam", "akan", "pada", "adalah",
            "ke", "oleh", "sebagai", "atau", "juga", "tersebut", "bisa", "ada", "saya", "kami", "mereka", "anda", "apa",
            "sudah", "belum", "karena", "jika"]),
        ("tr", ["ve", "bir", "bu", "da", "de", "için", "ile", "çok", "daha", "gibi", "olarak", "ama", "ne", "var", "yok",
            "ben", "sen", "o", "biz", "siz", "onlar", "değil", "mi", "mı", "mu", "mü", "ki", "göre", "kadar"]),
        ("pl", ["i", "w", "na", "z", "do", "się", "że", "nie", "jest", "to", "o", "co", "jak", "ale", "od", "po", "za",
            "tak", "przez", "dla", "są", "ten", "ta", "te", "być", "oraz", "czy", "już", "tylko", "jego", "jej", "ich"]),
        ("vi", ["và", "là", "của", "có", "không", "được", "trong", "một", "những", "các", "người", "cho", "với", "này",
            "đã", "để", "khi", "đến", "từ", "về", "như", "nhưng", "hoặc", "rất", "cũng", "đang", "sẽ", "theo", "tại",
            "tôi", "bạn", "chúng"]),
    ];

    public static string Detect(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return LanguageCatalog.English;
        }

        var han = 0;
        var hiragana = 0;
        var katakana = 0;
        var hangul = 0;
        var cyrillic = 0;
        var latin = 0;
        var arabic = 0;
        var thai = 0;
        var hebrew = 0;
        var greek = 0;
        var devanagari = 0;
        var traditional = 0;
        var simplified = 0;

        foreach (var rune in text.EnumerateRunes())
        {
            var value = rune.Value;
            if (value is >= 0x4E00 and <= 0x9FFF or >= 0x3400 and <= 0x4DBF or >= 0xF900 and <= 0xFAFF)
            {
                han++;
                var ch = (char)value;
                if (TraditionalOnly.Contains(ch))
                {
                    traditional++;
                }
                else if (SimplifiedOnly.Contains(ch))
                {
                    simplified++;
                }
            }
            else if (value is >= 0x3040 and <= 0x309F)
            {
                hiragana++;
            }
            else if (value is >= 0x30A0 and <= 0x30FF or >= 0x31F0 and <= 0x31FF)
            {
                katakana++;
            }
            else if (value is >= 0xAC00 and <= 0xD7AF or >= 0x1100 and <= 0x11FF)
            {
                hangul++;
            }
            else if (value is >= 0x0400 and <= 0x04FF)
            {
                cyrillic++;
            }
            else if (value is >= 0x0600 and <= 0x06FF or >= 0x0750 and <= 0x077F)
            {
                arabic++;
            }
            else if (value is >= 0x0E00 and <= 0x0E7F)
            {
                thai++;
            }
            else if (value is >= 0x0590 and <= 0x05FF)
            {
                hebrew++;
            }
            else if (value is >= 0x0370 and <= 0x03FF)
            {
                greek++;
            }
            else if (value is >= 0x0900 and <= 0x097F)
            {
                devanagari++;
            }
            else if (Rune.IsLetter(rune) && value < 0x0250)
            {
                latin++;
            }
        }

        if (hiragana + katakana > 0)
        {
            return "ja";
        }

        if (hangul > 0)
        {
            return "ko";
        }

        if (han > 0 && han >= latin * 0.8)
        {
            return traditional > simplified ? LanguageCatalog.TraditionalChinese : LanguageCatalog.SimplifiedChinese;
        }

        if (cyrillic > 0)
        {
            return text.Any(static c => c is 'і' or 'ї' or 'є' or 'ґ' or 'І' or 'Ї' or 'Є' or 'Ґ') ? "uk" : "ru";
        }

        if (arabic > 0)
        {
            return "ar";
        }

        if (thai > 0)
        {
            return "th";
        }

        if (hebrew > 0)
        {
            return "he";
        }

        if (greek > 0)
        {
            return "el";
        }

        if (devanagari > 0)
        {
            return "hi";
        }

        if (han > 0 && han * 3 >= (latin + cyrillic))
        {
            return traditional > simplified ? LanguageCatalog.TraditionalChinese : LanguageCatalog.SimplifiedChinese;
        }

        return DetectLatin(text);
    }

    private static string DetectLatin(string text)
    {
        // 强变音符号直接给出倾向，其余交给高频词打分。
        var hints = new Dictionary<string, int>(StringComparer.Ordinal);
        void Bump(string code, int score) => hints[code] = hints.GetValueOrDefault(code) + score;

        foreach (var ch in text)
        {
            switch (ch)
            {
                case 'đ' or 'ơ' or 'ư' or 'ạ' or 'ả' or 'ấ' or 'ầ' or 'ẩ' or 'ẫ' or 'ậ' or 'ắ' or 'ằ' or 'ẳ' or 'ẵ'
                    or 'ặ' or 'ẹ' or 'ẻ' or 'ẽ' or 'ế' or 'ề' or 'ể' or 'ễ' or 'ệ' or 'ỉ' or 'ị' or 'ọ' or 'ỏ' or 'ố'
                    or 'ồ' or 'ổ' or 'ỗ' or 'ộ' or 'ớ' or 'ờ' or 'ở' or 'ỡ' or 'ợ' or 'ụ' or 'ủ' or 'ứ' or 'ừ' or 'ử'
                    or 'ữ' or 'ự' or 'ỳ' or 'ỵ' or 'ỷ' or 'ỹ':
                    Bump("vi", 4);
                    break;
                case 'ğ' or 'ı' or 'ş' or 'İ' or 'Ğ' or 'Ş':
                    Bump("tr", 3);
                    break;
                case 'ł' or 'ą' or 'ę' or 'ś' or 'ź' or 'ż' or 'Ł' or 'Ą' or 'Ę' or 'Ś' or 'Ź' or 'Ż':
                    Bump("pl", 3);
                    break;
                case 'ã' or 'õ' or 'Ã' or 'Õ':
                    Bump("pt", 3);
                    break;
                case 'ä' or 'ö' or 'ü' or 'ß' or 'Ä' or 'Ö' or 'Ü':
                    Bump("de", 2);
                    break;
                case 'œ' or 'ç' or 'è' or 'ê' or 'ë' or 'î' or 'ï' or 'û' or 'ù' or 'ÿ' or 'Œ' or 'Ç' or 'È' or 'Ê' or 'Ë' or 'Î' or 'Ï' or 'Û' or 'Ù':
                    Bump("fr", 2);
                    break;
                case 'ñ' or '¿' or '¡' or 'Ñ':
                    Bump("es", 3);
                    break;
                case 'ì' or 'ò' or 'Ì' or 'Ò':
                    Bump("it", 1);
                    break;
            }
        }

        var tokens = Tokenize(text);
        foreach (var (code, words) in LatinLanguages)
        {
            var set = new HashSet<string>(words, StringComparer.Ordinal);
            var score = hints.GetValueOrDefault(code);
            foreach (var token in tokens)
            {
                if (set.Contains(token))
                {
                    score += 2;
                }
            }

            hints[code] = score;
        }

        var best = "en";
        var bestScore = 0;
        foreach (var (code, _) in LatinLanguages)
        {
            var score = hints.GetValueOrDefault(code);
            if (score > bestScore)
            {
                bestScore = score;
                best = code;
            }
        }

        return best;
    }

    private static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        var builder = new StringBuilder();
        foreach (var ch in text)
        {
            if (char.IsLetter(ch) || ch == '\'')
            {
                builder.Append(char.ToLowerInvariant(ch));
            }
            else if (builder.Length > 0)
            {
                tokens.Add(builder.ToString());
                builder.Clear();
            }
        }

        if (builder.Length > 0)
        {
            tokens.Add(builder.ToString());
        }

        return tokens;
    }
}
