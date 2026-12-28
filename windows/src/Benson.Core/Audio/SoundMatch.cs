using System.Globalization;
using System.Text;

namespace Benson.Core.Audio;

/// <summary>
/// How alike two names sound, from their spelling alone. Speech recognition writes down words it knows, so a name comes
/// back as an ordinary word that sounds the same ("bread" for "Brave"), and comparing letters misses it. Both are turned
/// into rough English sounds and compared sound by sound, where a "g" for a "k" costs little and a missing "s" a lot.
/// There is no list of names or of mishearings here. The same rules as <c>SoundMatch</c> on the Mac.
/// </summary>
/// <remarks>
/// One letter for each sound. Vowels: i (see) I (sit) e (bed) A (day) a (cat) o (hot, law) O (go) u (book, blue) @ (about)
/// Y (my) W (now) Q (boy). Consonants as written, with S (shop) Z (measure) C (chip) J (jam) T (thin) N (sing) y (yes).
/// </remarks>
public static class SoundMatch
{
    private const string Vowels = "iIeAaoOu@YWQ", VowelLetters = "aeiouy";

    private static readonly Dictionary<char, string> LetterNames = new()
    {
        ['a'] = "A", ['b'] = "bi", ['c'] = "si", ['d'] = "di", ['e'] = "i", ['f'] = "ef", ['g'] = "Ji", ['h'] = "AC", ['i'] = "Y", ['j'] = "JA",
        ['k'] = "kA", ['l'] = "el", ['m'] = "em", ['n'] = "en", ['o'] = "O", ['p'] = "pi", ['q'] = "kyu", ['r'] = "ar", ['s'] = "es", ['t'] = "ti",
        ['u'] = "yu", ['v'] = "vi", ['w'] = "d@b@lyu", ['x'] = "eks", ['y'] = "wY", ['z'] = "zi"
    };

    private static readonly string[] DigitNames = ["zirO", "wan", "tu", "Tri", "for", "fYv", "siks", "sev@n", "At", "nYn"];

    /// <summary>
    /// Spelling rules, longest first: what the letters are, and their sound. "^" is the start of the word, "$" its end, "V"
    /// any vowel letter, "K" any consonant letter. Only what is in round brackets is used up.
    /// </summary>
    private static readonly (string Pattern, string Sound)[] SpellingRules =
    [
        // Whole endings and openings
        ("^(kn)", "n"), ("^(gn)", "n"), ("^(wr)", "r"), ("^(ps)", "s"), ("^(pn)", "n"), ("^(wh)o", "h"), ("^(rh)", "r"),
        ("^(x)", "z"), ("^(ts)", "s"), ("^(mc)", "m@k"), ("(tion)$", "S@n"), ("(sion)$", "Z@n"), ("(cious)$", "S@s"),
        ("(tious)$", "S@s"), ("(ture)$", "C@r"), ("(sure)$", "Z@r"), ("(cial)", "S@l"), ("(tial)", "S@l"), ("(que)$", "k"),
        ("(gue)$", "g"), ("(ough)$", "O"), ("(ough)t", "o"), ("(augh)t", "o"), ("(eigh)", "A"), ("(igh)", "Y"), ("(ould)", "ud"),
        ("(mb)$", "m"), ("(mn)$", "m"), ("(sc)[iey]", "s"), ("(sch)", "sk"), ("(tch)", "C"), ("(dge)", "J"), ("(dg)", "J"), ("(ck)", "k"),
        ("(ph)", "f"), ("(gh)[aeiou]", "g"), ("(gh)", ""), ("(ch)r", "k"), ("(ch)", "C"), ("(sh)", "S"), ("(th)", "T"), ("(wh)", "w"),
        ("(ng)$", "N"), ("(ng)[aeiouylr]", "Ng"), ("(ng)", "N"), ("(nk)", "Nk"), ("(nx)", "Nks"), ("(qu)", "kw"), ("(q)", "k"), ("(cc)[iey]", "ks"), ("(cz)", "C"),
        ("(zz)", "ts"), ("(ssi)", "S"), ("(ti)[ao]", "S"), ("(ci)[ao]", "S"),
        // Vowel pairs and vowels before r
        ("(eau)", "O"), ("(ieu)", "yu"), ("(air)", "er"), ("(ear)$", "ir"), ("(ear)K", "@r"), ("(eer)", "ir"), ("(ier)$", "i@r"), ("(our)", "or"), ("(oor)", "or"), ("(oar)", "or"),
        ("(are)$", "er"), ("(ore)$", "or"), ("(ire)$", "Y@r"), ("(ure)$", "yur"), ("(ere)$", "ir"),
        ("(ai)", "A"), ("(ay)", "A"), ("(au)", "o"), ("(aw)", "o"), ("(ae)", "A"), ("(aa)", "o"), ("(ao)", "W"),
        ("(ee)", "i"), ("(ea)", "i"), ("(ei)", "A"), ("(ey)$", "i"), ("(ey)", "A"), ("(eu)", "yu"), ("(ew)", "yu"), ("(eo)", "iO"),
        ("(ie)$", "i"), ("(ie)K", "i"), ("(io)", "iO"), ("(ia)", "i@"), ("(oa)", "O"), ("(oe)$", "O"), ("(oe)", "O"), ("(oo)", "u"), ("(ou)", "W"), ("(ow)$", "O"), ("(ow)K", "W"), ("(ow)", "O"), ("(oi)", "Q"), ("(oy)", "Q"),
        ("(ue)$", "u"), ("(ui)", "u"), ("(ua)", "wa"), ("(uo)", "wO"), ("(uy)", "Y"),
        ("(ar)", "ar"), ("(er)", "@r"), ("(ir)", "@r"), ("(ur)", "@r"), ("(or)", "or"),
        // One vowel, one consonant, silent e
        ("(a)Ke$", "A"), ("(e)Ke$", "i"), ("(i)Ke$", "Y"), ("(o)Ke$", "O"), ("(u)Ke$", "yu"), ("(y)Ke$", "Y"),
        ("(a)Kes$", "A"), ("(i)Kes$", "Y"), ("(o)Kes$", "O"), ("(u)Kes$", "yu"),
        ("K(le)$", "@l"), ("K(les)$", "@lz"), ("K(re)$", "@r"), ("K(ed)$", "d"),
        ("(i)V", "Y"), ("(u)Ki", "yu"), ("(u)Ka", "u"), ("^(e)K[aeiou]", "i"), ("^K(e)$", "i"), ("^K(o)$", "O"), ("^K(y)$", "Y"),
        ("^(y)", "y"), ("V(y)V", "y"), ("(y)$", "i"), ("(y)", "I"), ("V[xKK](e)$", ""), ("K(e)$", ""), ("(a)$", "@"), ("(i)$", "i"), ("(o)$", "O"), ("(u)$", "u"), ("(e)$", ""),
        ("(o)KV", "O"), ("(a)KV", "a"), ("(a)", "a"), ("(e)", "e"), ("(i)", "I"), ("(o)", "o"), ("(u)", "@"),
        // Consonants
        ("(bb)", "b"), ("(dd)", "d"), ("(ff)", "f"), ("(gg)", "g"), ("(ll)", "l"), ("(mm)", "m"), ("(nn)", "n"), ("(pp)", "p"), ("(rr)", "r"), ("(ss)", "s"), ("(tt)", "t"), ("(kk)", "k"), ("(cc)", "k"), ("(vv)", "v"),
        ("(c)[iey]", "s"), ("(c)", "k"), ("(ge)$", "J"), ("(g)[ey]", "J"), ("(g)", "g"), ("(j)", "J"), ("V(s)$", "z"), ("[bdglmnrvw](s)$", "z"), ("V(s)V", "z"), ("(s)", "s"),
        ("(x)", "ks"), ("(z)", "z"), ("V(h)$", ""), ("V(h)K", ""), ("(h)", "h"), ("(w)V", "w"), ("(w)r", ""), ("(w)", ""),
        ("(b)", "b"), ("(d)", "d"), ("(f)", "f"), ("(k)", "k"), ("(l)", "l"), ("(m)", "m"), ("(n)", "n"), ("(p)", "p"), ("(r)", "r"), ("(t)", "t"), ("(v)", "v")
    ];

    /// <param name="Elements">"^", "$", "V", "K", or the letters that fit there.</param>
    /// <param name="First">Where the letters begin that are used up. <paramref name="Length"/> says how many they are.</param>
    private sealed record Rule(IReadOnlyList<string> Elements, int First, int Length, string Sound);

    /// <summary>By the first letter they use up.</summary>
    private static readonly ILookup<char, Rule> Rules = SpellingRules.Select(r => Read(r.Pattern, r.Sound)).ToLookup(r => r.Elements[r.First][0]);

    private static Rule Read(string pattern, string sound)
    {
        var elements = new List<string>();
        int first = 0, length = 0;
        for (int i = 0; i < pattern.Length; i++)
        {
            switch (pattern[i])
            {
                case '(': first = elements.Count; break;
                case ')': length = elements.Count - first; break;
                case '[':
                    int close = pattern.IndexOf(']', i);
                    string letters = pattern[(i + 1)..close];
                    elements.Add(letters.Contains('K') ? "K" : letters);
                    i = close;
                    break;
                default: elements.Add(pattern[i].ToString()); break;
            }
        }
        return new Rule(elements, first, length, sound);
    }

    private static bool Fits(Rule rule, string word, int at)
    {
        at -= rule.First;
        foreach (string element in rule.Elements)
        {
            bool isLetter = at >= 0 && at < word.Length;
            // The start and the end stand between letters.
            bool fits = element switch
            {
                "^" => at == -1,
                "$" => at == word.Length,
                "V" => isLetter && VowelLetters.Contains(word[at]),
                "K" => isLetter && !VowelLetters.Contains(word[at]),
                _ => isLetter && element.Contains(word[at])
            };
            if (!fits) return false;
            at++;
        }
        return true;
    }

    /// <summary>Rough English sounds of one word of letters a to z.</summary>
    private static string SoundsOf(string word)
    {
        var sounds = new StringBuilder();
        int at = 0;
        while (at < word.Length)
        {
            var rule = Rules[word[at]].FirstOrDefault(r => Fits(r, word, at));
            if (rule is not null) Say(sounds, rule.Sound);
            at += rule?.Length ?? 1;
        }
        return sounds.ToString();
    }

    /// <summary>The same sound twice in a row is one.</summary>
    private static void Say(StringBuilder said, string sounds)
    {
        foreach (char sound in sounds)
            if (said.Length == 0 || said[^1] != sound) said.Append(sound);
    }

    // ---------------- a name's words ----------------

    /// <summary>The words of a name as people say them: "ChatGPT" is chat and GPT, an accent does not count.</summary>
    private static List<string> Words(string name)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        char before = ' ';
        void End()
        {
            if (word.Length > 0) words.Add(word.ToString());
            word.Clear();
        }
        foreach (char c in name.Normalize(NormalizationForm.FormKD))
        {
            if (char.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetter(c) || char.IsNumber(c))
            {
                if ((char.IsUpper(c) && char.IsLower(before)) || char.IsNumber(c) != char.IsNumber(before)) End();
                word.Append(c);
            }
            else if (c is not ('\'' or '\u2019')) End();
            before = c;
        }
        End();
        return words;
    }

    private static bool HasVowel(string word) => word.ToLowerInvariant().Any(c => VowelLetters.Contains(c));

    /// <summary>Letters said one by one: "X", "VLC", "GPT".</summary>
    private static bool IsSpelledOut(string word) =>
        word.Length == 1 || (word.Length <= 4 && word.All(char.IsUpper)) || (word.Length <= 5 && word.All(char.IsLetter) && !HasVowel(word));

    /// <summary>The ways a name may be said. Most have one; capitals that also read as a word have two ("OBS").</summary>
    internal static List<string> Pronunciations(string name)
    {
        var words = Words(name);
        if (words.Count == 0) return [];
        string Pronounce(bool spellsCapitals)
        {
            var said = new StringBuilder();
            foreach (string word in words)
            {
                string low = word.ToLowerInvariant();
                if (low.All(char.IsNumber)) Say(said, string.Concat(low.Select(c => char.IsAsciiDigit(c) ? DigitNames[c - '0'] : string.Empty)));
                else if (word.Length == 1 || (spellsCapitals && IsSpelledOut(word))) Say(said, string.Concat(low.Select(c => LetterNames.GetValueOrDefault(c, string.Empty))));
                else Say(said, SoundsOf(string.Concat(low.Where(char.IsAsciiLetterLower))));
            }
            return said.ToString();
        }
        string first = Pronounce(spellsCapitals: true);
        // The last letter of the alphabet has two names.
        if (words is ["z" or "Z"]) return [first, "zed"];
        return words.Any(w => w.Length > 1 && IsSpelledOut(w) && HasVowel(w)) ? [first, Pronounce(spellsCapitals: false)] : [first];
    }

    // ---------------- how alike ----------------

    private static bool IsVowel(char sound) => Vowels.Contains(sound);

    /// <summary>What a sound is worth: a missing vowel or "h" is heard past, a missing "s" is not.</summary>
    private static double Weight(char sound) => sound switch
    {
        '@' => 0.3,
        _ when IsVowel(sound) => 0.5,
        'h' or 'y' or 'w' => 0.6,
        _ => 1
    };

    private static readonly Dictionary<(char, char), double> Near = Alike(
        // The same mouth shape with and without voice, then sounds that are mistaken for each other.
        ("pb td kg fv sz SZ CJ", 0.25),
        ("mn nN mN", 0.4),
        ("Tf Ts Tt Td Tv Sz sS CS JZ Ct Jd zZ", 0.45),
        ("vw vb rw", 0.5),
        ("lr", 0.7),
        ("iI eI ea @I @a @o @e @u oO ou uO AI Ae aW ao Oo", 0.12));

    private static Dictionary<(char, char), double> Alike(params (string Pairs, double Cost)[] groups)
    {
        var near = new Dictionary<(char, char), double>();
        foreach (var (pairs, cost) in groups)
            foreach (string pair in pairs.Split(' '))
                near[(pair[0], pair[1])] = near[(pair[1], pair[0])] = cost;
        return near;
    }

    private static double SwapCost(char a, char b) =>
        a == b ? 0 : Near.TryGetValue((a, b), out double cost) ? cost : IsVowel(a) != IsVowel(b) ? 1.6 : IsVowel(a) ? 0.4 : 0.9;

    /// <summary>An "r" after a vowel is silent in many accents, and a "d" or "t" after an "n" is often swallowed.</summary>
    private static double DropCost(string sounds, int at) =>
        at > 0 && ((sounds[at] == 'r' && IsVowel(sounds[at - 1])) || (sounds[at] is 'd' or 't' && sounds[at - 1] == 'n')) ? 0.4 : Weight(sounds[at]);

    private static double Compare(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return 0;
        var row = new double[b.Length + 1];
        for (int j = 0; j < b.Length; j++) row[j + 1] = row[j] + DropCost(b, j);
        for (int i = 0; i < a.Length; i++)
        {
            double drop = DropCost(a, i), diagonal = row[0];
            row[0] += drop;
            for (int j = 0; j < b.Length; j++)
            {
                double best = Math.Min(diagonal + SwapCost(a[i], b[j]), Math.Min(row[j + 1] + drop, row[j] + DropCost(b, j)));
                diagonal = row[j + 1];
                row[j + 1] = best;
            }
        }
        return Math.Max(0, 1 - row[^1] / Math.Max(a.Sum(s => Weight(s)), b.Sum(s => Weight(s))));
    }

    /// <summary>How alike they sound, from 0 to 1 for the same sounds, over the ways each may be said.</summary>
    public static double Likeness(string heard, string name) => Likeness(Pronunciations(heard), name);

    /// <summary>The same for a name that is compared with many: <paramref name="heard"/> is how it may be said.</summary>
    internal static double Likeness(IReadOnlyList<string> heard, string name)
    {
        var names = Pronunciations(name);
        return heard.SelectMany(_ => names, (a, b) => Compare(a, b)).DefaultIfEmpty().Max();
    }
}
