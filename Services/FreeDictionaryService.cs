using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace YaziciCS.Services
{
    public sealed class DictionaryTranslationItem
    {
        public string Word { get; init; } = "";
        public List<string> BackTranslations { get; init; } = new();
        public double Score { get; init; }
    }

    public sealed class DictionaryPosGroup
    {
        public string PartOfSpeechRaw { get; init; } = "";
        public string PartOfSpeechTr { get; init; } = "";
        public string BadgeColorHex { get; init; } = "#2563EB";
        public List<DictionaryTranslationItem> Translations { get; init; } = new();
    }

    public sealed class DictionaryDefinitionItem
    {
        public string PartOfSpeechTr { get; init; } = "";
        public string Definition { get; init; } = "";
        public string? Example { get; init; }
        public string? Author { get; init; }
        public string SourceTag { get; init; } = "";
    }

    public sealed class DictionaryExampleItem
    {
        public string SourceSentence { get; init; } = "";
        public string? TargetSentence { get; init; }
        public string SourceTag { get; init; } = "";
    }

    public sealed class DictionaryLookupResult
    {
        public bool IsSuccess { get; init; }
        public string Query { get; init; } = "";
        public string SourceLang { get; init; } = "tr";
        public string TargetLang { get; init; } = "en";
        public string PrimaryTranslation { get; init; } = "";
        public string? Phonetic { get; init; }
        public string? AudioUrl { get; init; }
        public string? Etymology { get; init; }
        public List<DictionaryPosGroup> PosGroups { get; init; } = new();
        public List<DictionaryDefinitionItem> Definitions { get; init; } = new();
        public List<DictionaryExampleItem> Examples { get; init; } = new();
        public List<string> Synonyms { get; init; } = new();
        public List<string> Antonyms { get; init; } = new();
        public List<string> Idioms { get; init; } = new();
        public List<string> SourcesUsed { get; init; } = new();
        public string? ErrorMessage { get; init; }

        /// <summary>
        /// Tüm sözlük sonucunu panoya kopyalanabilir temiz düz metin olarak biçimlendirir.
        /// </summary>
        public string FormatAsPlainText()
        {
            var sb = new StringBuilder();
            sb.Append($"{Query} ({SourceLang.ToUpperInvariant()} → {TargetLang.ToUpperInvariant()}): {PrimaryTranslation}");
            if (!string.IsNullOrWhiteSpace(Phonetic))
            {
                sb.Append($" [{Phonetic}]");
            }
            sb.AppendLine();

            if (!string.IsNullOrWhiteSpace(Etymology))
            {
                sb.AppendLine($"Köken: {Etymology}");
            }

            if (PosGroups.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("— Anlamlar ve Kelime Türleri —");
                foreach (var group in PosGroups)
                {
                    string words = string.Join(", ", group.Translations.Take(10).Select(t => t.Word));
                    sb.AppendLine($"[{group.PartOfSpeechTr}] {words}");
                }
            }

            if (Definitions.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("— Tanımlar —");
                int idx = 1;
                foreach (var def in Definitions.Take(6))
                {
                    string posPrefix = string.IsNullOrWhiteSpace(def.PartOfSpeechTr) ? "" : $"({def.PartOfSpeechTr}) ";
                    sb.AppendLine($"{idx++}. {posPrefix}{def.Definition}");
                    if (!string.IsNullOrWhiteSpace(def.Example))
                    {
                        sb.AppendLine($"   Örnek: \"{def.Example}\"");
                    }
                }
            }

            if (Examples.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("— Örnek Cümleler —");
                foreach (var ex in Examples.Take(5))
                {
                    sb.AppendLine($"• {ex.SourceSentence}");
                    if (!string.IsNullOrWhiteSpace(ex.TargetSentence))
                    {
                        sb.AppendLine($"  → {ex.TargetSentence}");
                    }
                }
            }

            if (Synonyms.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Eş Anlamlılar: " + string.Join(", ", Synonyms.Take(12)));
            }

            if (Antonyms.Count > 0)
            {
                sb.AppendLine("Zıt Anlamlılar: " + string.Join(", ", Antonyms.Take(10)));
            }

            if (Idioms.Count > 0)
            {
                sb.AppendLine("Deyimler / Atasözleri: " + string.Join(" • ", Idioms.Take(6)));
            }

            return sb.ToString().Trim();
        }
    }

    /// <summary>
    /// Tamamen ücretsiz, API anahtarsız hibrit sözlük motoru.
    /// Paralel olarak Google Sözlük (translate_a/single), Free Dictionary API (İngilizce),
    /// TDK Güncel Türkçe Sözlük (Türkçe) ve Tatoeba (çift dilli örnek cümleler) kaynaklarını birleştirir.
    /// </summary>
    public static class FreeDictionaryService
    {
        private static readonly HttpClient HttpClient = new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(5),
            AutomaticDecompression = DecompressionMethods.All
        });

        private static readonly Regex HtmlTagRegex = new("<[^>]+>", RegexOptions.Compiled);

        static FreeDictionaryService()
        {
            HttpClient.DefaultRequestHeaders.TryAddWithoutValidation(
                "User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36");
        }

        public static async Task<DictionaryLookupResult> LookupAsync(string rawQuery, string sourceLang, string targetLang)
        {
            string query = (rawQuery ?? "").Trim();
            if (string.IsNullOrWhiteSpace(query))
            {
                return new DictionaryLookupResult
                {
                    IsSuccess = false,
                    ErrorMessage = "Lütfen aramak istediğiniz bir kelime yazın."
                };
            }

            sourceLang = string.IsNullOrWhiteSpace(sourceLang) ? "tr" : sourceLang.ToLowerInvariant();
            targetLang = string.IsNullOrWhiteSpace(targetLang) ? "en" : targetLang.ToLowerInvariant();

            if (sourceLang.Equals(targetLang, StringComparison.OrdinalIgnoreCase))
            {
                return new DictionaryLookupResult
                {
                    IsSuccess = false,
                    Query = query,
                    SourceLang = sourceLang,
                    TargetLang = targetLang,
                    ErrorMessage = "Kaynak ve hedef diller aynı seçildi. Lütfen farklı diller seçin."
                };
            }

            bool isSingleOrShortTerm = query.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 3;

            // Paralel olarak ücretsiz kaynakları çağır
            Task<GoogleDictData?> googleTask = FetchGoogleSingleAsync(query, sourceLang, targetLang);
            Task<FreeDictData?> freeDictTask = (sourceLang == "en" && isSingleOrShortTerm)
                ? FetchFreeDictionaryEnAsync(query)
                : Task.FromResult<FreeDictData?>(null);
            Task<TdkData?> tdkTask = (sourceLang == "tr" && isSingleOrShortTerm)
                ? FetchTdkAsync(query)
                : Task.FromResult<TdkData?>(null);
            Task<List<DictionaryExampleItem>> tatoebaTask = isSingleOrShortTerm
                ? FetchTatoebaExamplesAsync(query, sourceLang, targetLang)
                : Task.FromResult(new List<DictionaryExampleItem>());

            await Task.WhenAll(googleTask, freeDictTask, tdkTask, tatoebaTask);

            GoogleDictData? google = googleTask.Result;
            FreeDictData? freeDict = freeDictTask.Result;
            TdkData? tdk = tdkTask.Result;
            List<DictionaryExampleItem> tatoebaExamples = tatoebaTask.Result;

            // Eğer hedef İngilizceyse ve kaynakta fonetik/ses yoksa, birincil İngilizce çeviri için de FreeDictionary'den ses çekebiliriz
            string primaryTranslation = google?.PrimaryTranslation ?? "";
            if (string.IsNullOrWhiteSpace(primaryTranslation))
            {
                primaryTranslation = await FreeTranslationService.TranslateDirectAsync(query, sourceLang, targetLang);
            }

            if (string.IsNullOrWhiteSpace(primaryTranslation) && freeDict == null && tdk == null)
            {
                return new DictionaryLookupResult
                {
                    IsSuccess = false,
                    Query = query,
                    SourceLang = sourceLang,
                    TargetLang = targetLang,
                    ErrorMessage = "Eşleşen anlam veya çeviri bulunamadı. İnternet bağlantınızı kontrol edin."
                };
            }

            var sourcesUsed = new List<string>();
            if (google != null) sourcesUsed.Add("Google Sözlük");
            if (freeDict != null) sourcesUsed.Add("Free Dictionary API");
            if (tdk != null) sourcesUsed.Add("TDK Sözlük");
            if (tatoebaExamples.Count > 0) sourcesUsed.Add("Tatoeba");

            // 1. Kelime türlerine göre gruplanmış çeviriler (Google bd)
            var posGroups = new List<DictionaryPosGroup>();
            if (google != null && google.PosGroups.Count > 0)
            {
                posGroups.AddRange(google.PosGroups);
            }
            else if (!string.IsNullOrWhiteSpace(primaryTranslation))
            {
                string inferredPos = tdk?.PrimaryPos ?? freeDict?.PrimaryPos ?? "Genel";
                posGroups.Add(new DictionaryPosGroup
                {
                    PartOfSpeechRaw = inferredPos,
                    PartOfSpeechTr = MapPartOfSpeechTurkish(inferredPos),
                    BadgeColorHex = GetPosColorHex(inferredPos),
                    Translations = new List<DictionaryTranslationItem>
                    {
                        new DictionaryTranslationItem { Word = primaryTranslation, Score = 1.0 }
                    }
                });
            }

            // 2. Tanımlar (TDK -> FreeDict -> Google md sırasıyla birleştir, tekrarı önle)
            var definitions = new List<DictionaryDefinitionItem>();
            var seenDefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddDefinition(DictionaryDefinitionItem item)
            {
                string key = item.Definition.Trim();
                if (key.Length < 3 || !seenDefs.Add(key)) return;
                definitions.Add(item);
            }

            if (tdk != null)
            {
                foreach (var d in tdk.Definitions.Take(6)) AddDefinition(d);
            }
            if (freeDict != null)
            {
                foreach (var d in freeDict.Definitions.Take(6)) AddDefinition(d);
            }
            if (google != null)
            {
                foreach (var d in google.Definitions.Take(6)) AddDefinition(d);
            }

            // 3. Örnek cümleler (Önce Tatoeba çift dilli -> TDK -> FreeDict -> Google ex)
            var examples = new List<DictionaryExampleItem>();
            var seenEx = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddExample(DictionaryExampleItem ex)
            {
                string key = ex.SourceSentence.Trim();
                if (key.Length < 4 || !seenEx.Add(key)) return;
                examples.Add(ex);
            }

            foreach (var ex in tatoebaExamples.Take(4)) AddExample(ex);
            if (tdk != null)
            {
                foreach (var ex in tdk.Examples.Take(3)) AddExample(ex);
            }
            if (freeDict != null)
            {
                foreach (var ex in freeDict.Examples.Take(3)) AddExample(ex);
            }
            if (google != null)
            {
                foreach (var ex in google.Examples.Take(3)) AddExample(ex);
            }

            // 4. Eş anlamlılar & Zıt anlamlılar
            var synonyms = new List<string>();
            var seenSyn = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { query };
            void AddSynonyms(IEnumerable<string> items)
            {
                foreach (string s in items)
                {
                    string clean = s.Trim();
                    if (clean.Length > 1 && seenSyn.Add(clean))
                        synonyms.Add(clean);
                }
            }

            if (freeDict != null) AddSynonyms(freeDict.Synonyms);
            if (google != null) AddSynonyms(google.Synonyms);

            var antonyms = new List<string>();
            if (freeDict != null)
            {
                antonyms.AddRange(freeDict.Antonyms.Distinct(StringComparer.OrdinalIgnoreCase).Take(10));
            }

            // Fonetik & Ses
            string? phonetic = freeDict?.Phonetic;
            if (string.IsNullOrWhiteSpace(phonetic))
            {
                phonetic = google?.Phonetic;
            }

            string? audioUrl = freeDict?.AudioUrl;

            return new DictionaryLookupResult
            {
                IsSuccess = true,
                Query = query,
                SourceLang = sourceLang,
                TargetLang = targetLang,
                PrimaryTranslation = primaryTranslation,
                Phonetic = phonetic,
                AudioUrl = audioUrl,
                Etymology = tdk?.Etymology,
                PosGroups = posGroups,
                Definitions = definitions.Take(8).ToList(),
                Examples = examples.Take(6).ToList(),
                Synonyms = synonyms.Take(16).ToList(),
                Antonyms = antonyms,
                Idioms = tdk?.Idioms.Take(8).ToList() ?? new List<string>(),
                SourcesUsed = sourcesUsed
            };
        }

        // ==================== 1. GOOGLE TRANSLATE_A/SINGLE ====================

        private sealed class GoogleDictData
        {
            public string PrimaryTranslation { get; set; } = "";
            public string? Phonetic { get; set; }
            public List<DictionaryPosGroup> PosGroups { get; } = new();
            public List<DictionaryDefinitionItem> Definitions { get; } = new();
            public List<DictionaryExampleItem> Examples { get; } = new();
            public List<string> Synonyms { get; } = new();
        }

        private static async Task<GoogleDictData?> FetchGoogleSingleAsync(string query, string sourceLang, string targetLang)
        {
            try
            {
                string uri = "https://translate.googleapis.com/translate_a/single" +
                             "?client=gtx" +
                             "&sl=" + Uri.EscapeDataString(sourceLang) +
                             "&tl=" + Uri.EscapeDataString(targetLang) +
                             "&dt=t&dt=bd&dt=md&dt=ex&dt=ss&dt=rm" +
                             "&q=" + Uri.EscapeDataString(query);

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(7));
                string json = await HttpClient.GetStringAsync(uri, cts.Token);
                using JsonDocument doc = JsonDocument.Parse(json);
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0) return null;

                var data = new GoogleDictData();

                // [0]: Ana çeviri + fonetik
                if (root[0].ValueKind == JsonValueKind.Array)
                {
                    var transSb = new StringBuilder();
                    foreach (var seg in root[0].EnumerateArray())
                    {
                        if (seg.ValueKind != JsonValueKind.Array) continue;
                        if (seg.GetArrayLength() > 0 && seg[0].ValueKind == JsonValueKind.String)
                        {
                            transSb.Append(seg[0].GetString());
                        }
                        if (seg.GetArrayLength() > 3 && seg[3].ValueKind == JsonValueKind.String)
                        {
                            string? ph = seg[3].GetString();
                            if (!string.IsNullOrWhiteSpace(ph) && string.IsNullOrWhiteSpace(data.Phonetic))
                            {
                                data.Phonetic = ph.Trim();
                            }
                        }
                    }
                    data.PrimaryTranslation = transSb.ToString().Trim();
                }

                // [1]: Çift dilli sözlük (bd) - kelime türlerine göre tüm anlamlar + ters çeviriler
                if (root.GetArrayLength() > 1 && root[1].ValueKind == JsonValueKind.Array)
                {
                    foreach (var posEntry in root[1].EnumerateArray())
                    {
                        if (posEntry.ValueKind != JsonValueKind.Array || posEntry.GetArrayLength() < 2) continue;

                        string rawPos = posEntry[0].ValueKind == JsonValueKind.String
                            ? (posEntry[0].GetString() ?? "Genel")
                            : "Genel";

                        var translations = new List<DictionaryTranslationItem>();

                        // Detaylı liste index 2'de: [[kelime, [ters ceviri...], null, skor], ...]
                        if (posEntry.GetArrayLength() > 2 && posEntry[2].ValueKind == JsonValueKind.Array)
                        {
                            foreach (var detailed in posEntry[2].EnumerateArray())
                            {
                                if (detailed.ValueKind != JsonValueKind.Array || detailed.GetArrayLength() == 0) continue;
                                string word = detailed[0].ValueKind == JsonValueKind.String ? (detailed[0].GetString() ?? "").Trim() : "";
                                if (string.IsNullOrWhiteSpace(word)) continue;

                                var backList = new List<string>();
                                if (detailed.GetArrayLength() > 1 && detailed[1].ValueKind == JsonValueKind.Array)
                                {
                                    foreach (var b in detailed[1].EnumerateArray())
                                    {
                                        if (b.ValueKind == JsonValueKind.String)
                                        {
                                            string bs = (b.GetString() ?? "").Trim();
                                            if (!string.IsNullOrWhiteSpace(bs) && backList.Count < 4)
                                                backList.Add(bs);
                                        }
                                    }
                                }

                                double score = 0;
                                if (detailed.GetArrayLength() > 3 && detailed[3].ValueKind == JsonValueKind.Number)
                                {
                                    detailed[3].TryGetDouble(out score);
                                }

                                translations.Add(new DictionaryTranslationItem
                                {
                                    Word = word,
                                    BackTranslations = backList,
                                    Score = score
                                });
                            }
                        }

                        // Detaylı liste boşsa index 1'deki düz listeyi kullan
                        if (translations.Count == 0 && posEntry[1].ValueKind == JsonValueKind.Array)
                        {
                            foreach (var w in posEntry[1].EnumerateArray())
                            {
                                if (w.ValueKind == JsonValueKind.String)
                                {
                                    string ws = (w.GetString() ?? "").Trim();
                                    if (!string.IsNullOrWhiteSpace(ws))
                                    {
                                        translations.Add(new DictionaryTranslationItem { Word = ws });
                                    }
                                }
                            }
                        }

                        if (translations.Count > 0)
                        {
                            data.PosGroups.Add(new DictionaryPosGroup
                            {
                                PartOfSpeechRaw = rawPos,
                                PartOfSpeechTr = MapPartOfSpeechTurkish(rawPos),
                                BadgeColorHex = GetPosColorHex(rawPos),
                                Translations = translations.Take(12).ToList()
                            });
                        }
                    }
                }

                // [11]: Eş anlamlılar (ss)
                if (root.GetArrayLength() > 11 && root[11].ValueKind == JsonValueKind.Array)
                {
                    foreach (var posSyn in root[11].EnumerateArray())
                    {
                        if (posSyn.ValueKind != JsonValueKind.Array || posSyn.GetArrayLength() < 2) continue;
                        if (posSyn[1].ValueKind != JsonValueKind.Array) continue;

                        foreach (var synGroup in posSyn[1].EnumerateArray())
                        {
                            if (synGroup.ValueKind != JsonValueKind.Array || synGroup.GetArrayLength() == 0) continue;
                            if (synGroup[0].ValueKind != JsonValueKind.Array) continue;

                            foreach (var syn in synGroup[0].EnumerateArray())
                            {
                                if (syn.ValueKind == JsonValueKind.String)
                                {
                                    string s = (syn.GetString() ?? "").Trim();
                                    if (!string.IsNullOrWhiteSpace(s) && !s.Contains(' ') && data.Synonyms.Count < 16)
                                    {
                                        data.Synonyms.Add(s);
                                    }
                                }
                            }
                        }
                    }
                }

                // [12]: Tanımlar (md)
                if (root.GetArrayLength() > 12 && root[12].ValueKind == JsonValueKind.Array)
                {
                    foreach (var posDef in root[12].EnumerateArray())
                    {
                        if (posDef.ValueKind != JsonValueKind.Array || posDef.GetArrayLength() < 2) continue;
                        string rawPos = posDef[0].ValueKind == JsonValueKind.String ? (posDef[0].GetString() ?? "") : "";
                        string posTr = MapPartOfSpeechTurkish(rawPos);
                        if (posDef[1].ValueKind != JsonValueKind.Array) continue;

                        int addedForPos = 0;
                        foreach (var defEntry in posDef[1].EnumerateArray())
                        {
                            if (defEntry.ValueKind != JsonValueKind.Array || defEntry.GetArrayLength() == 0) continue;
                            string defText = defEntry[0].ValueKind == JsonValueKind.String ? (defEntry[0].GetString() ?? "").Trim() : "";
                            if (string.IsNullOrWhiteSpace(defText)) continue;

                            string? exText = null;
                            if (defEntry.GetArrayLength() > 2 && defEntry[2].ValueKind == JsonValueKind.String)
                            {
                                exText = CleanHtml(defEntry[2].GetString());
                            }

                            data.Definitions.Add(new DictionaryDefinitionItem
                            {
                                PartOfSpeechTr = posTr,
                                Definition = defText,
                                Example = exText,
                                SourceTag = "Google"
                            });

                            addedForPos++;
                            if (addedForPos >= 2) break;
                        }
                    }
                }

                // [13]: Örnek cümleler (ex)
                if (root.GetArrayLength() > 13 && root[13].ValueKind == JsonValueKind.Array && root[13].GetArrayLength() > 0)
                {
                    var exList = root[13][0];
                    if (exList.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var exEntry in exList.EnumerateArray())
                        {
                            if (exEntry.ValueKind != JsonValueKind.Array || exEntry.GetArrayLength() == 0) continue;
                            if (exEntry[0].ValueKind != JsonValueKind.String) continue;

                            string cleaned = CleanHtml(exEntry[0].GetString());
                            if (!string.IsNullOrWhiteSpace(cleaned))
                            {
                                data.Examples.Add(new DictionaryExampleItem
                                {
                                    SourceSentence = CapitalizeFirst(cleaned),
                                    SourceTag = "Google"
                                });
                            }
                            if (data.Examples.Count >= 4) break;
                        }
                    }
                }

                return data;
            }
            catch
            {
                return null;
            }
        }

        // ==================== 2. FREE DICTIONARY API (EN) ====================

        private sealed class FreeDictData
        {
            public string? Phonetic { get; set; }
            public string? AudioUrl { get; set; }
            public string? PrimaryPos { get; set; }
            public List<DictionaryDefinitionItem> Definitions { get; } = new();
            public List<DictionaryExampleItem> Examples { get; } = new();
            public List<string> Synonyms { get; } = new();
            public List<string> Antonyms { get; } = new();
        }

        private static async Task<FreeDictData?> FetchFreeDictionaryEnAsync(string word)
        {
            try
            {
                string uri = $"https://api.dictionaryapi.dev/api/v2/entries/en/{Uri.EscapeDataString(word.ToLowerInvariant())}";
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                using var resp = await HttpClient.GetAsync(uri, cts.Token);
                if (!resp.IsSuccessStatusCode) return null;

                string json = await resp.Content.ReadAsStringAsync();
                using JsonDocument doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0) return null;

                var data = new FreeDictData();
                var entry = doc.RootElement[0];

                if (entry.TryGetProperty("phonetic", out var phEl) && phEl.ValueKind == JsonValueKind.String)
                {
                    data.Phonetic = phEl.GetString()?.Trim();
                }

                if (entry.TryGetProperty("phonetics", out var phonetics) && phonetics.ValueKind == JsonValueKind.Array)
                {
                    foreach (var p in phonetics.EnumerateArray())
                    {
                        if (string.IsNullOrWhiteSpace(data.Phonetic) &&
                            p.TryGetProperty("text", out var txtEl) && txtEl.ValueKind == JsonValueKind.String)
                        {
                            string? t = txtEl.GetString()?.Trim();
                            if (!string.IsNullOrWhiteSpace(t)) data.Phonetic = t;
                        }

                        if (p.TryGetProperty("audio", out var audioEl) && audioEl.ValueKind == JsonValueKind.String)
                        {
                            string? a = audioEl.GetString()?.Trim();
                            if (!string.IsNullOrWhiteSpace(a))
                            {
                                // US veya UK telaffuzunu önceliklendir
                                if (string.IsNullOrWhiteSpace(data.AudioUrl) ||
                                    a.Contains("-us.", StringComparison.OrdinalIgnoreCase) ||
                                    a.Contains("-uk.", StringComparison.OrdinalIgnoreCase))
                                {
                                    data.AudioUrl = a;
                                }
                            }
                        }
                    }
                }

                if (entry.TryGetProperty("meanings", out var meanings) && meanings.ValueKind == JsonValueKind.Array)
                {
                    foreach (var m in meanings.EnumerateArray())
                    {
                        string rawPos = m.TryGetProperty("partOfSpeech", out var posEl) && posEl.ValueKind == JsonValueKind.String
                            ? (posEl.GetString() ?? "")
                            : "";
                        if (string.IsNullOrWhiteSpace(data.PrimaryPos) && !string.IsNullOrWhiteSpace(rawPos))
                            data.PrimaryPos = rawPos;

                        string posTr = MapPartOfSpeechTurkish(rawPos);

                        if (m.TryGetProperty("synonyms", out var synsEl) && synsEl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var s in synsEl.EnumerateArray())
                                if (s.ValueKind == JsonValueKind.String) data.Synonyms.Add(s.GetString() ?? "");
                        }
                        if (m.TryGetProperty("antonyms", out var antsEl) && antsEl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var a in antsEl.EnumerateArray())
                                if (a.ValueKind == JsonValueKind.String) data.Antonyms.Add(a.GetString() ?? "");
                        }

                        if (m.TryGetProperty("definitions", out var defsEl) && defsEl.ValueKind == JsonValueKind.Array)
                        {
                            int added = 0;
                            foreach (var d in defsEl.EnumerateArray())
                            {
                                string defText = d.TryGetProperty("definition", out var dt) && dt.ValueKind == JsonValueKind.String
                                    ? (dt.GetString() ?? "").Trim()
                                    : "";
                                string? exText = d.TryGetProperty("example", out var ex) && ex.ValueKind == JsonValueKind.String
                                    ? ex.GetString()?.Trim()
                                    : null;

                                if (!string.IsNullOrWhiteSpace(defText) && added < 2)
                                {
                                    data.Definitions.Add(new DictionaryDefinitionItem
                                    {
                                        PartOfSpeechTr = posTr,
                                        Definition = defText,
                                        Example = exText,
                                        SourceTag = "FreeDict"
                                    });
                                    added++;
                                }

                                if (!string.IsNullOrWhiteSpace(exText) && data.Examples.Count < 4)
                                {
                                    data.Examples.Add(new DictionaryExampleItem
                                    {
                                        SourceSentence = exText!,
                                        SourceTag = "FreeDict"
                                    });
                                }
                            }
                        }
                    }
                }

                return data;
            }
            catch
            {
                return null;
            }
        }

        // ==================== 3. TDK GÜNCEL TÜRKÇE SÖZLÜK ====================

        private sealed class TdkData
        {
            public string? PrimaryPos { get; set; }
            public string? Etymology { get; set; }
            public List<DictionaryDefinitionItem> Definitions { get; } = new();
            public List<DictionaryExampleItem> Examples { get; } = new();
            public List<string> Idioms { get; } = new();
        }

        private static async Task<TdkData?> FetchTdkAsync(string word)
        {
            try
            {
                string trLower = word.ToLower(new System.Globalization.CultureInfo("tr-TR"));
                string uri = $"https://sozluk.gov.tr/gts?ara={Uri.EscapeDataString(trLower)}";

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                using var resp = await HttpClient.GetAsync(uri, cts.Token);
                if (!resp.IsSuccessStatusCode) return null;

                string json = await resp.Content.ReadAsStringAsync();
                if (json.Contains("\"error\"", StringComparison.OrdinalIgnoreCase)) return null;

                using JsonDocument doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0) return null;

                var data = new TdkData();
                var entry = doc.RootElement[0];

                if (entry.TryGetProperty("lisan", out var lisanEl) && lisanEl.ValueKind == JsonValueKind.String)
                {
                    string? lisan = lisanEl.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(lisan)) data.Etymology = lisan;
                }

                if (entry.TryGetProperty("anlamlarListe", out var anlamlar) && anlamlar.ValueKind == JsonValueKind.Array)
                {
                    string lastPos = "";
                    foreach (var a in anlamlar.EnumerateArray())
                    {
                        string anlamText = a.TryGetProperty("anlam", out var anlamEl) && anlamEl.ValueKind == JsonValueKind.String
                            ? (anlamEl.GetString() ?? "").Trim()
                            : "";
                        if (string.IsNullOrWhiteSpace(anlamText)) continue;

                        string pos = "";
                        if (a.TryGetProperty("ozelliklerListe", out var ozEl) && ozEl.ValueKind == JsonValueKind.Array)
                        {
                            var posNames = new List<string>();
                            foreach (var oz in ozEl.EnumerateArray())
                            {
                                if (oz.TryGetProperty("tam_adi", out var tamAdi) && tamAdi.ValueKind == JsonValueKind.String)
                                {
                                    string p = (tamAdi.GetString() ?? "").Trim();
                                    if (!string.IsNullOrWhiteSpace(p)) posNames.Add(p);
                                }
                            }
                            if (posNames.Count > 0)
                            {
                                pos = string.Join(", ", posNames);
                                lastPos = pos;
                            }
                        }

                        if (string.IsNullOrWhiteSpace(pos)) pos = lastPos;
                        if (string.IsNullOrWhiteSpace(data.PrimaryPos) && !string.IsNullOrWhiteSpace(pos))
                            data.PrimaryPos = pos;

                        string? firstExample = null;
                        string? author = null;

                        if (a.TryGetProperty("orneklerListe", out var ornekler) && ornekler.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var orn in ornekler.EnumerateArray())
                            {
                                string ornText = orn.TryGetProperty("ornek", out var oEl) && oEl.ValueKind == JsonValueKind.String
                                    ? (oEl.GetString() ?? "").Trim()
                                    : "";
                                if (string.IsNullOrWhiteSpace(ornText)) continue;

                                string? yzr = null;
                                if (orn.TryGetProperty("yazar", out var yzrArr) && yzrArr.ValueKind == JsonValueKind.Array && yzrArr.GetArrayLength() > 0)
                                {
                                    if (yzrArr[0].TryGetProperty("tam_adi", out var yName) && yName.ValueKind == JsonValueKind.String)
                                    {
                                        yzr = yName.GetString()?.Trim();
                                    }
                                }

                                firstExample ??= ornText;
                                author ??= yzr;

                                if (data.Examples.Count < 4)
                                {
                                    data.Examples.Add(new DictionaryExampleItem
                                    {
                                        SourceSentence = ornText,
                                        TargetSentence = string.IsNullOrWhiteSpace(yzr) ? null : $"— {yzr}",
                                        SourceTag = "TDK"
                                    });
                                }
                            }
                        }

                        data.Definitions.Add(new DictionaryDefinitionItem
                        {
                            PartOfSpeechTr = string.IsNullOrWhiteSpace(pos) ? "Sözcük" : MapPartOfSpeechTurkish(pos),
                            Definition = anlamText,
                            Example = firstExample,
                            Author = author,
                            SourceTag = "TDK"
                        });
                    }
                }

                if (entry.TryGetProperty("atasozu", out var atasozu) && atasozu.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in atasozu.EnumerateArray())
                    {
                        if (item.TryGetProperty("madde", out var mEl) && mEl.ValueKind == JsonValueKind.String)
                        {
                            string m = (mEl.GetString() ?? "").Trim();
                            if (!string.IsNullOrWhiteSpace(m)) data.Idioms.Add(m);
                        }
                    }
                }

                return data.Definitions.Count > 0 ? data : null;
            }
            catch
            {
                return null;
            }
        }

        // ==================== 4. TATOEBA (ÇİFT DİLLİ ÖRNEK CÜMLELER) ====================

        private static async Task<List<DictionaryExampleItem>> FetchTatoebaExamplesAsync(string query, string sourceLang, string targetLang)
        {
            var results = new List<DictionaryExampleItem>();
            string? fromIso3 = ToIso3(sourceLang);
            string? toIso3 = ToIso3(targetLang);
            if (fromIso3 == null || toIso3 == null) return results;

            try
            {
                string uri = $"https://tatoeba.org/en/api_v0/search?from={fromIso3}&to={toIso3}" +
                             $"&query={Uri.EscapeDataString(query)}&trans_filter=limit&trans_to={toIso3}";

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                using var resp = await HttpClient.GetAsync(uri, cts.Token);
                if (!resp.IsSuccessStatusCode) return results;

                string json = await resp.Content.ReadAsStringAsync();
                using JsonDocument doc = JsonDocument.Parse(json);

                if (!doc.RootElement.TryGetProperty("results", out var resArr) || resArr.ValueKind != JsonValueKind.Array)
                    return results;

                var candidates = new List<(string src, string trg, int score)>();

                foreach (var item in resArr.EnumerateArray())
                {
                    string srcText = item.TryGetProperty("text", out var tEl) && tEl.ValueKind == JsonValueKind.String
                        ? (tEl.GetString() ?? "").Trim()
                        : "";
                    if (srcText.Length < 8 || srcText.Length > 150) continue;

                    string? bestTrans = null;
                    if (item.TryGetProperty("translations", out var transGroups) && transGroups.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var grp in transGroups.EnumerateArray())
                        {
                            if (grp.ValueKind != JsonValueKind.Array) continue;
                            foreach (var tr in grp.EnumerateArray())
                            {
                                string lang = tr.TryGetProperty("lang", out var lEl) && lEl.ValueKind == JsonValueKind.String
                                    ? (lEl.GetString() ?? "")
                                    : "";
                                if (!lang.Equals(toIso3, StringComparison.OrdinalIgnoreCase)) continue;

                                string trText = tr.TryGetProperty("text", out var trTextEl) && trTextEl.ValueKind == JsonValueKind.String
                                    ? (trTextEl.GetString() ?? "").Trim()
                                    : "";
                                if (string.IsNullOrWhiteSpace(trText)) continue;

                                bool isDirect = tr.TryGetProperty("isDirect", out var dirEl) && dirEl.ValueKind == JsonValueKind.True;
                                bestTrans = trText;
                                if (isDirect) break;
                            }
                            if (!string.IsNullOrWhiteSpace(bestTrans)) break;
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(bestTrans))
                    {
                        // Orta uzunlukta (20-90 karakter) doğal cümleleri öne çıkar
                        int idealScore = (srcText.Length >= 20 && srcText.Length <= 90) ? 10 : 5;
                        candidates.Add((srcText, bestTrans!, idealScore));
                    }
                }

                foreach (var c in candidates.OrderByDescending(x => x.score).Take(4))
                {
                    results.Add(new DictionaryExampleItem
                    {
                        SourceSentence = c.src,
                        TargetSentence = c.trg,
                        SourceTag = "Tatoeba"
                    });
                }
            }
            catch { }

            return results;
        }

        // ==================== HELPERS ====================

        private static string? ToIso3(string lang) => lang.ToLowerInvariant() switch
        {
            "tr" => "tur",
            "en" => "eng",
            "fr" => "fra",
            "nl" => "nld",
            "de" => "deu",
            "es" => "spa",
            "it" => "ita",
            "ru" => "rus",
            _ => null
        };

        public static string MapPartOfSpeechTurkish(string rawPos)
        {
            if (string.IsNullOrWhiteSpace(rawPos)) return "Genel";
            string lower = rawPos.Trim().ToLowerInvariant();

            // Daha spesifik türler önce kontrol edilmeli ("adverb" içinde "verb" ve "ad" geçer)
            if (lower.Contains("adverb") || lower.Contains("zarf") || lower.Contains("belirteç")) return "Zarf";
            if (lower.Contains("adjective") || lower.Contains("sıfat")) return "Sıfat";
            if (lower.Contains("pronoun") || lower.Contains("zamir") || lower.Contains("adıl")) return "Zamir";
            if (lower.Contains("preposition") || lower.Contains("edat") || lower.Contains("ilgeç")) return "Edat";
            if (lower.Contains("conjunction") || lower.Contains("bağlaç")) return "Bağlaç";
            if (lower.Contains("interjection") || lower.Contains("exclamation") || lower.Contains("ünlem")) return "Ünlem";
            if (lower.Contains("determiner") || lower.Contains("article") || lower.Contains("tanımlık")) return "Tanımlık";
            if (lower.Contains("abbreviation") || lower.Contains("kısaltma")) return "Kısaltma";
            if (lower.Contains("prefix") || lower.Contains("ön ek")) return "Ön Ek";
            if (lower.Contains("suffix") || lower.Contains("son ek")) return "Son Ek";
            if (lower.Contains("verb") || lower.Contains("fiil") || lower.Contains("eylem") || lower.Contains("geçişli") || lower.Contains("geçişsiz")) return "Fiil";
            if (lower.Contains("noun") || lower.Contains("isim") || lower == "ad") return "İsim";

            return CapitalizeFirst(rawPos.Trim());
        }

        public static string GetPosColorHex(string rawPos)
        {
            string lower = (rawPos ?? "").Trim().ToLowerInvariant();
            if (lower.Contains("adverb") || lower.Contains("zarf")) return "#DB2777";       // Pembe
            if (lower.Contains("adjective") || lower.Contains("sıfat")) return "#D97706";  // Kehribar
            if (lower.Contains("pronoun") || lower.Contains("zamir")) return "#7C3AED";    // Mor
            if (lower.Contains("preposition") || lower.Contains("edat")) return "#0891B2"; // Camgöbeği
            if (lower.Contains("conjunction") || lower.Contains("bağlaç")) return "#4F46E5"; // İndigo
            if (lower.Contains("interjection") || lower.Contains("ünlem")) return "#DC2626"; // Kırmızı
            if (lower.Contains("verb") || lower.Contains("fiil") || lower.Contains("geçiş")) return "#059669"; // Zümrüt
            if (lower.Contains("noun") || lower.Contains("isim") || lower == "ad") return "#2563EB"; // Mavi
            return "#334155";
        }

        private static string CleanHtml(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            string stripped = HtmlTagRegex.Replace(text, "");
            return WebUtility.HtmlDecode(stripped).Trim();
        }

        private static string CapitalizeFirst(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            return char.ToUpper(s[0]) + s[1..];
        }
    }
}
