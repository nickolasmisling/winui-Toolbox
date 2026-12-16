using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Toolbox.Extension.UtilitiesHub.Core;

public enum PasswordStrengthTier
{
    Weak = 0,
    Fair = 1,
    Strong = 2,
    VeryStrong = 3,
    Fortress = 4
}

public sealed record PasswordOptions(
    int Length = 20,
    bool IncludeUppercase = true,
    bool IncludeLowercase = true,
    bool IncludeDigits = true,
    bool IncludeSymbols = true,
    bool ExcludeAmbiguous = false,
    int Count = 1);

public sealed record PassphraseOptions(
    int WordCount = 5,
    string Separator = "-",
    bool CapitalizeWords = true,
    bool AppendNumber = true,
    int Count = 1);

public sealed record PasswordStrengthInfo(
    double EntropyBits,
    double ShannonEntropyBits,
    PasswordStrengthTier Tier,
    string TierLabel,
    string EstimatedCrackTime,
    int PoolSize);

public sealed record GeneratedSecret(
    string Value,
    PasswordStrengthInfo Strength);

public sealed record PasswordGenerationBatch(
    bool Success,
    IReadOnlyList<GeneratedSecret> Items,
    string? ErrorMessage = null);

/// <summary>
/// Cryptographically secure password &amp; Diceware passphrase generator backed exclusively
/// by <see cref="RandomNumberGenerator.GetInt32(int)"/> (never <see cref="Random"/>),
/// with exact combinatorial + Shannon entropy analysis and offline GPU crack-time estimates.
/// </summary>
public static class PasswordGeneratorService
{
    public const int MinPasswordLength = 8;
    public const int MaxPasswordLength = 128;
    public const int MinWordCount = 3;
    public const int MaxWordCount = 10;
    public const int MinBulkCount = 1;
    public const int MaxBulkCount = 20;

    public const string UppercaseChars = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    public const string LowercaseChars = "abcdefghijklmnopqrstuvwxyz";
    public const string DigitChars = "0123456789";
    public const string SymbolChars = "!@#$%^&*()-_=+[]{};:,.<>?/~|";
    public const string AmbiguousChars = "0O1lI|";

    // Clean, distinct 512-word English Diceware wordlist (9.0 bits of entropy per word).
    private static readonly string[] DicewareWordlist =
    [
        "acorn", "agate", "alder", "algae", "alloy", "almond", "amber", "anchor",
        "angel", "anise", "anvil", "apex", "apple", "apron", "arbor", "arch",
        "arena", "argon", "arrow", "aspen", "aster", "atlas", "atom", "attic",
        "audio", "aurora", "autumn", "avocado", "awning", "axis", "azure", "badge",
        "bagel", "baker", "bamboo", "banjo", "banner", "banyan", "barley", "barrel",
        "basalt", "basin", "basket", "beacon", "beaker", "beaver", "beech", "beetle",
        "belfry", "bell", "berry", "beryl", "bison", "blade", "blaze", "blimp",
        "bliss", "blizzard", "blossom", "board", "bobcat", "boiler", "bonfire", "bonnet",
        "bonsai", "border", "boulder", "boxcar", "bramble", "branch", "brass", "breeze",
        "brick", "bridge", "bridle", "brine", "bronze", "brook", "brush", "bubble",
        "bucket", "buckle", "budget", "buffer", "bugle", "bullet", "bumper", "bundle",
        "bunker", "buoy", "burrow", "bushel", "butter", "button", "cabin", "cable",
        "cacao", "cactus", "cadet", "cairn", "calico", "camera", "camper", "canal",
        "canary", "candle", "cannon", "canoe", "canopy", "canvas", "canyon", "caper",
        "capsule", "carafe", "carbon", "cargo", "caribou", "carpet", "carrot", "carton",
        "carver", "cashew", "castle", "catnip", "cavern", "cedar", "celery", "cellar",
        "cement", "center", "ceramic", "chalet", "chalk", "chamber", "channel", "chapel",
        "charter", "chasm", "cherry", "chess", "chest", "chime", "chisel", "chorus",
        "chrome", "cider", "cinder", "cinema", "cipher", "circle", "circus", "citadel",
        "citron", "citrus", "clasp", "clause", "clover", "cluster", "coach", "cobalt",
        "cobble", "cocoa", "coffee", "collar", "colony", "column", "comet", "compass",
        "condor", "conifer", "copper", "coral", "cordial", "cornet", "corona", "corral",
        "corridor", "cosmos", "cotton", "cougar", "county", "coupon", "course", "courtyard",
        "cradle", "craft", "crater", "crayon", "creek", "crest", "cricket", "crimson",
        "crocus", "croquet", "crown", "cruise", "crumb", "crystal", "cubby", "cuckoo",
        "culvert", "cupola", "curfew", "curio", "currant", "cursor", "curtain", "cushion",
        "custom", "cyclone", "cygnet", "cymbal", "cypress", "dagger", "dahlia", "dairy",
        "damask", "dancer", "dandelion", "dapple", "dart", "dash", "dawn", "daybreak",
        "deacon", "decade", "decoy", "delta", "deluge", "denim", "depot", "desert",
        "design", "detail", "device", "diadem", "dial", "diamond", "diary", "diesel",
        "digit", "dinghy", "dinner", "diode", "dipper", "direct", "dirigible", "discus",
        "diver", "dock", "dolmen", "dolphin", "domain", "domino", "donkey", "doodle",
        "doorway", "dormer", "dorsal", "dosage", "double", "dough", "dove", "dowel",
        "dragon", "drape", "drawer", "dream", "dredge", "drift", "drill", "drizzle",
        "drone", "droplet", "drum", "dryad", "duchy", "duet", "duffel", "dugout",
        "dune", "duplex", "dusk", "duster", "dynamo", "eagle", "earl", "earth",
        "easel", "easter", "ebony", "echo", "eclipse", "eddy", "edifice", "editor",
        "egret", "eider", "elbow", "elder", "electra", "element", "elfin", "elixir",
        "elm", "ember", "emblem", "emerald", "emery", "empire", "enamel", "enclave",
        "encore", "endive", "engine", "enigma", "ensign", "entry", "envoy", "epoch",
        "epoxy", "equator", "equinox", "ermine", "errand", "escort", "estuary", "etching",
        "ether", "ethos", "eureka", "evening", "evergreen", "exodus", "fable", "fabric",
        "facade", "facet", "factor", "falcon", "fallow", "fanfare", "farad", "fathom",
        "faucet", "fauna", "feather", "fedora", "feline", "fellow", "fender", "fennel",
        "ferret", "ferry", "festoon", "fiddle", "field", "fiesta", "figment", "figure",
        "filbert", "fillet", "filter", "finale", "finch", "finger", "finial", "fjord",
        "flagon", "flannel", "flare", "flask", "flaxen", "fleece", "fleet", "flicker",
        "flint", "flipper", "float", "flock", "flora", "floret", "flotsam", "flounder",
        "flour", "flower", "flute", "flyway", "fodder", "foible", "folder", "foliage",
        "folio", "fondue", "forage", "forest", "forge", "format", "fortress", "forum",
        "fossil", "fountain", "foxglove", "fractal", "frame", "fresco", "frigate", "fringe",
        "fritter", "frock", "frond", "frost", "fudge", "fulcrum", "funnel", "furlong",
        "furnace", "furrow", "fusion", "gable", "gadget", "galaxy", "galley", "gallon",
        "gallop", "gambit", "gander", "gantry", "garage", "garden", "garland", "garlic",
        "garnet", "garret", "garter", "gasket", "gateway", "gather", "gaucho", "gauntlet",
        "gazebo", "gazelle", "gearbox", "gecko", "gelatin", "gelato", "gemini", "gemstone",
        "gender", "genesis", "genius", "gentle", "geode", "gerbil", "geyser", "ghost",
        "gibbon", "giblet", "gilded", "gimbal", "ginger", "ginkgo", "giraffe", "girder",
        "glacier", "glade", "glamour", "glance", "glider", "glimmer", "glint", "glisten",
        "global", "globe", "glory", "gloss", "glove", "gloxinia", "glucose", "glyph",
        "gnarled", "gnome", "goblet", "goblin", "goggle", "golden", "golem", "gondola",
        "gopher", "gorge", "gossamer", "gothic", "gourd", "govern", "grackle", "grade",
        "graham", "grain", "gram", "granary", "granite", "granny", "granola", "grape",
        "graph", "grapple", "gravel", "gravity", "gravy", "grebe", "gremlin", "grid",
        "griffin", "griddle", "grinder", "gristle", "grizzly", "grocer", "grommet", "groove",
        "grotto", "ground", "grouse", "grove", "growler", "grub", "grumble", "guanaco",
        "guard", "guava", "gudgeon", "guide", "guild", "guitar", "gulch", "gully",
        "gumbo", "gumdrop", "gunnel", "guppy", "gurgle", "gusher", "gusset", "gusto",
        "gutter", "gypsum", "gyrate", "gyro", "habitat", "hackle", "haddock", "hail",
        "halberd", "halcyon", "halibut", "hallway", "halogen", "halter", "hamlet", "hammer",
        "hammock", "hamper", "hamster", "handbag", "handle", "hangar", "hansom", "harbor",
        "hardy", "harper", "harmony", "harness", "harpist", "harpoon", "harrier", "harrow",
        "harvest", "hassle", "hassock", "hatbox", "hatch", "hatchet", "hauler", "haven",
        "hawker", "hawser", "hawthorn", "hayloft", "hayride", "hazard", "hazel", "header",
        "healer", "hearth", "heather", "heave", "heaven", "hectare", "hedge", "hedgehog"
    ];

    public static IReadOnlyList<string> Wordlist => DicewareWordlist;

    public static PasswordGenerationBatch GeneratePasswords(PasswordOptions options)
    {
        int length = Math.Clamp(options.Length, MinPasswordLength, MaxPasswordLength);
        int count = Math.Clamp(options.Count, MinBulkCount, MaxBulkCount);

        var enabledPools = new List<string>(4);
        if (options.IncludeUppercase) enabledPools.Add(FilterAmbiguous(UppercaseChars, options.ExcludeAmbiguous));
        if (options.IncludeLowercase) enabledPools.Add(FilterAmbiguous(LowercaseChars, options.ExcludeAmbiguous));
        if (options.IncludeDigits) enabledPools.Add(FilterAmbiguous(DigitChars, options.ExcludeAmbiguous));
        if (options.IncludeSymbols) enabledPools.Add(FilterAmbiguous(SymbolChars, options.ExcludeAmbiguous));

        enabledPools.RemoveAll(string.IsNullOrEmpty);
        if (enabledPools.Count == 0)
        {
            return new PasswordGenerationBatch(false, Array.Empty<GeneratedSecret>(), "Enable at least one character class.");
        }

        var combinedSb = new StringBuilder();
        var seenChars = new HashSet<char>();
        foreach (string pool in enabledPools)
        {
            foreach (char ch in pool)
            {
                if (seenChars.Add(ch))
                {
                    combinedSb.Append(ch);
                }
            }
        }

        string combinedPool = combinedSb.ToString();
        double poolEntropyBits = length * Math.Log2(combinedPool.Length);

        var results = new List<GeneratedSecret>(count);
        for (int n = 0; n < count; n++)
        {
            char[] chars = new char[length];
            int idx = 0;

            // Guarantee at least one character from every enabled class.
            foreach (string pool in enabledPools)
            {
                chars[idx++] = pool[RandomNumberGenerator.GetInt32(pool.Length)];
            }

            // Fill remaining slots uniformly from combined pool.
            while (idx < length)
            {
                chars[idx++] = combinedPool[RandomNumberGenerator.GetInt32(combinedPool.Length)];
            }

            // Cryptographically unbiased Fisher-Yates shuffle.
            for (int i = chars.Length - 1; i > 0; i--)
            {
                int j = RandomNumberGenerator.GetInt32(i + 1);
                (chars[i], chars[j]) = (chars[j], chars[i]);
            }

            string password = new(chars);
            PasswordStrengthInfo strength = AnalyzeStrength(password, poolEntropyBits, combinedPool.Length);
            results.Add(new GeneratedSecret(password, strength));
        }

        return new PasswordGenerationBatch(true, results);
    }

    public static PasswordGenerationBatch GeneratePassphrases(PassphraseOptions options)
    {
        int wordCount = Math.Clamp(options.WordCount, MinWordCount, MaxWordCount);
        int count = Math.Clamp(options.Count, MinBulkCount, MaxBulkCount);
        string separator = options.Separator ?? "-";

        // 512 words => 9.0 bits/word; optional 2-digit number (00..99) adds log2(100) ≈ 6.6439 bits.
        double entropyBits = (wordCount * Math.Log2(DicewareWordlist.Length))
            + (options.AppendNumber ? Math.Log2(100.0) : 0.0);

        var results = new List<GeneratedSecret>(count);
        for (int n = 0; n < count; n++)
        {
            var parts = new string[wordCount];
            for (int w = 0; w < wordCount; w++)
            {
                string word = DicewareWordlist[RandomNumberGenerator.GetInt32(DicewareWordlist.Length)];
                if (options.CapitalizeWords && word.Length > 0)
                {
                    word = char.ToUpperInvariant(word[0]) + word[1..];
                }
                parts[w] = word;
            }

            string phrase = string.Join(separator, parts);
            if (options.AppendNumber)
            {
                int num = RandomNumberGenerator.GetInt32(100);
                phrase += separator + num.ToString("D2", CultureInfo.InvariantCulture);
            }

            PasswordStrengthInfo strength = AnalyzeStrength(phrase, entropyBits, DicewareWordlist.Length);
            results.Add(new GeneratedSecret(phrase, strength));
        }

        return new PasswordGenerationBatch(true, results);
    }

    public static PasswordStrengthInfo AnalyzeStrength(string value, double? knownPoolEntropyBits = null, int? knownPoolSize = null)
    {
        if (string.IsNullOrEmpty(value))
        {
            return new PasswordStrengthInfo(0.0, 0.0, PasswordStrengthTier.Weak, "Weak", "Instant", 0);
        }

        double shannonBits = ComputeShannonEntropyBits(value);
        int inferredPoolSize = knownPoolSize ?? InferCharacterPoolSize(value);
        double poolBits = knownPoolEntropyBits ?? (inferredPoolSize > 1 ? value.Length * Math.Log2(inferredPoolSize) : 0.0);

        // For arbitrary user-supplied passwords (no known generator pool), guard against repetitive strings like "aaaaaaaa".
        double effectiveBits = knownPoolEntropyBits.HasValue
            ? poolBits
            : Math.Min(poolBits, Math.Max(shannonBits * 1.4, shannonBits));

        PasswordStrengthTier tier = effectiveBits switch
        {
            < 40.0 => PasswordStrengthTier.Weak,
            < 60.0 => PasswordStrengthTier.Fair,
            < 80.0 => PasswordStrengthTier.Strong,
            < 100.0 => PasswordStrengthTier.VeryStrong,
            _ => PasswordStrengthTier.Fortress
        };

        string label = tier switch
        {
            PasswordStrengthTier.Weak => "Weak",
            PasswordStrengthTier.Fair => "Fair",
            PasswordStrengthTier.Strong => "Strong",
            PasswordStrengthTier.VeryStrong => "Very Strong",
            _ => "Fortress"
        };

        string crackTime = EstimateOfflineCrackTime(effectiveBits);
        return new PasswordStrengthInfo(
            EntropyBits: Math.Round(effectiveBits, 1),
            ShannonEntropyBits: Math.Round(shannonBits, 1),
            Tier: tier,
            TierLabel: label,
            EstimatedCrackTime: crackTime,
            PoolSize: inferredPoolSize);
    }

    public static double ComputeShannonEntropyBits(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0.0;
        }

        var counts = new Dictionary<char, int>();
        foreach (char ch in text)
        {
            counts.TryGetValue(ch, out int current);
            counts[ch] = current + 1;
        }

        double len = text.Length;
        double entropyPerChar = 0.0;
        foreach (int freq in counts.Values)
        {
            double p = freq / len;
            entropyPerChar -= p * Math.Log2(p);
        }

        return entropyPerChar * len;
    }

    /// <summary>
    /// Estimates average time to crack at 10 billion (10¹⁰) offline fast-hash guesses/second.
    /// </summary>
    public static string EstimateOfflineCrackTime(double entropyBits)
    {
        if (entropyBits <= 1.0)
        {
            return "Instant";
        }

        // Average attempts = 2^(bits - 1); at 10^10 guesses/sec.
        double log10Seconds = ((entropyBits - 1.0) * Math.Log10(2.0)) - 10.0;
        if (log10Seconds < -1.0)
        {
            return "< 0.1 seconds";
        }

        if (log10Seconds > 24.0)
        {
            return "Trillions+ years";
        }

        double seconds = Math.Pow(10.0, log10Seconds);
        if (seconds < 60.0) return $"{seconds:0.#} seconds";

        double minutes = seconds / 60.0;
        if (minutes < 60.0) return $"{minutes:0.#} minutes";

        double hours = minutes / 60.0;
        if (hours < 24.0) return $"{hours:0.#} hours";

        double days = hours / 24.0;
        if (days < 365.25) return $"{days:0.#} days";

        double years = days / 365.25;
        if (years < 1_000.0) return $"{years:0.#} years";
        if (years < 1_000_000.0) return $"{years / 1_000.0:0.#} thousand years";
        if (years < 1_000_000_000.0) return $"{years / 1_000_000.0:0.#} million years";
        if (years < 1_000_000_000_000.0) return $"{years / 1_000_000_000.0:0.#} billion years";
        return "Trillions+ years";
    }

    private static string FilterAmbiguous(string chars, bool excludeAmbiguous)
    {
        if (!excludeAmbiguous)
        {
            return chars;
        }

        var sb = new StringBuilder(chars.Length);
        foreach (char ch in chars)
        {
            if (AmbiguousChars.IndexOf(ch) < 0)
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }

    private static int InferCharacterPoolSize(string value)
    {
        bool hasLower = false, hasUpper = false, hasDigit = false, hasSymbol = false, hasUnicode = false;
        foreach (char ch in value)
        {
            if (ch is >= 'a' and <= 'z') hasLower = true;
            else if (ch is >= 'A' and <= 'Z') hasUpper = true;
            else if (ch is >= '0' and <= '9') hasDigit = true;
            else if (ch <= 127) hasSymbol = true;
            else hasUnicode = true;
        }

        int size = 0;
        if (hasLower) size += 26;
        if (hasUpper) size += 26;
        if (hasDigit) size += 10;
        if (hasSymbol) size += 32;
        if (hasUnicode) size += 64;
        return size;
    }
}
