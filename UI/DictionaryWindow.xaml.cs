using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using YaziciCS.Managers;
using YaziciCS.Services;

namespace YaziciCS.UI
{
    public partial class DictionaryWindow : Window
    {
        private static readonly List<string> RecentQueries = new();

        private bool isInitializing = true;
        private int searchVersion;
        private DictionaryLookupResult? currentResult;
        private DispatcherTimer? copyResetTimer;

        public DictionaryWindow()
        {
            InitializeComponent();
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            LoadSavedLanguages();
            RefreshRecentSearchesUI();
            isInitializing = false;
            TxtSearch.Focus();
        }

        protected override void OnClosed(EventArgs e)
        {
            copyResetTimer?.Stop();
            SpeechPlaybackService.Stop();
            base.OnClosed(e);
        }

        /// <summary>
        /// Dış modüllerden (Yüzen Menü veya Çeviri Sonucu penceresi) belirli bir kelimeyi
        /// sözlükte doğrudan aramak için kullanılır.
        /// </summary>
        public void SearchWord(string word, string? sourceLang = null, string? targetLang = null)
        {
            if (string.IsNullOrWhiteSpace(word)) return;

            isInitializing = true;
            if (!string.IsNullOrWhiteSpace(sourceLang))
            {
                SelectComboItem(CmbSourceLang, sourceLang);
                SettingsManager.Current.DictionarySourceLang = sourceLang.ToLowerInvariant();
            }
            if (!string.IsNullOrWhiteSpace(targetLang))
            {
                SelectComboItem(CmbTargetLang, targetLang);
                SettingsManager.Current.DictionaryTargetLang = targetLang.ToLowerInvariant();
            }
            isInitializing = false;

            if (!string.IsNullOrWhiteSpace(sourceLang) || !string.IsNullOrWhiteSpace(targetLang))
            {
                SettingsManager.Save();
            }

            TxtSearch.Text = word.Trim();
            TxtSearch.CaretIndex = TxtSearch.Text.Length;
            PerformSearch();
        }

        private void LoadSavedLanguages()
        {
            string savedSource = (SettingsManager.Current.DictionarySourceLang ?? "tr").ToLowerInvariant();
            string savedTarget = (SettingsManager.Current.DictionaryTargetLang ?? "en").ToLowerInvariant();

            SelectComboItem(CmbSourceLang, savedSource);
            SelectComboItem(CmbTargetLang, savedTarget);
        }

        private static void SelectComboItem(ComboBox combo, string langCode)
        {
            foreach (ComboBoxItem item in combo.Items)
            {
                if (item.Tag is string tag && tag.Equals(langCode, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedItem = item;
                    return;
                }
            }
            if (combo.Items.Count > 0) combo.SelectedIndex = 0;
        }

        private static string GetSelectedLangCode(ComboBox combo, string defaultVal)
        {
            if (combo.SelectedItem is ComboBoxItem item && item.Tag is string tag)
            {
                return tag;
            }
            return defaultVal;
        }

        private void CmbLang_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isInitializing) return;

            string source = GetSelectedLangCode(CmbSourceLang, "tr");
            string target = GetSelectedLangCode(CmbTargetLang, "en");

            SettingsManager.Current.DictionarySourceLang = source;
            SettingsManager.Current.DictionaryTargetLang = target;
            SettingsManager.Save();
        }

        private void BtnSwapLang_Click(object sender, RoutedEventArgs e)
        {
            string source = GetSelectedLangCode(CmbSourceLang, "tr");
            string target = GetSelectedLangCode(CmbTargetLang, "en");

            isInitializing = true;
            SelectComboItem(CmbSourceLang, target);
            SelectComboItem(CmbTargetLang, source);
            isInitializing = false;

            SettingsManager.Current.DictionarySourceLang = target;
            SettingsManager.Current.DictionaryTargetLang = source;
            SettingsManager.Save();

            if (!string.IsNullOrWhiteSpace(TxtSearch.Text))
            {
                PerformSearch();
            }
        }

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            bool empty = string.IsNullOrEmpty(TxtSearch.Text);
            if (TxtPlaceholder != null)
                TxtPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            if (BtnClearSearch != null)
                BtnClearSearch.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        }

        private void BtnClearSearch_Click(object sender, RoutedEventArgs e)
        {
            TxtSearch.Text = "";
            TxtSearch.Focus();
        }

        private async void BtnPasteSearch_Click(object sender, RoutedEventArgs e)
        {
            string clip = (await TextService.GetClipboardTextAsync()).Trim();
            if (!string.IsNullOrWhiteSpace(clip))
            {
                TxtSearch.Text = clip;
                TxtSearch.CaretIndex = TxtSearch.Text.Length;
                PerformSearch();
            }
        }

        private void SampleWord_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string spec)
            {
                string[] parts = spec.Split('|');
                if (parts.Length == 3)
                {
                    SearchWord(parts[0], parts[1], parts[2]);
                }
            }
        }

        private void TxtSearch_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                PerformSearch();
            }
        }

        private void BtnSearch_Click(object sender, RoutedEventArgs e)
        {
            PerformSearch();
        }

        private async void PerformSearch()
        {
            string query = (TxtSearch.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(query))
            {
                ShowEmptyOrMessage("Lütfen sözlükte aramak istediğiniz bir kelime yazın.");
                return;
            }

            string sourceLang = GetSelectedLangCode(CmbSourceLang, "tr");
            string targetLang = GetSelectedLangCode(CmbTargetLang, "en");

            if (sourceLang.Equals(targetLang, StringComparison.OrdinalIgnoreCase))
            {
                ShowEmptyOrMessage("Kaynak ve hedef diller aynı seçildi. Lütfen farklı diller seçin.");
                return;
            }

            int version = ++searchVersion;
            PnlEmptyState.Visibility = Visibility.Collapsed;
            ScrResult.Visibility = Visibility.Collapsed;
            PnlLoading.Visibility = Visibility.Visible;
            BtnSearch.IsEnabled = false;
            TxtSources.Text = "";

            try
            {
                var result = await FreeDictionaryService.LookupAsync(query, sourceLang, targetLang);
                if (version != searchVersion) return;

                PnlLoading.Visibility = Visibility.Collapsed;

                if (!result.IsSuccess)
                {
                    currentResult = null;
                    ShowEmptyOrMessage(result.ErrorMessage ?? "Eşleşen anlam bulunamadı.");
                    return;
                }

                currentResult = result;
                AddRecentQuery(query);
                RenderResultCards(result);

                ScrResult.Visibility = Visibility.Visible;
                ScrResult.ScrollToTop();

                int meaningCount = result.PosGroups.Sum(g => g.Translations.Count);
                int exampleCount = result.Examples.Count;
                TxtSources.Text = $"{meaningCount} anlam • {exampleCount} örnek";
            }
            catch (Exception ex)
            {
                if (version != searchVersion) return;
                PnlLoading.Visibility = Visibility.Collapsed;
                ShowEmptyOrMessage($"Arama sırasında hata oluştu: {ex.Message}");
            }
            finally
            {
                if (version == searchVersion)
                {
                    BtnSearch.IsEnabled = true;
                }
            }
        }

        private void ShowEmptyOrMessage(string message)
        {
            ResultsContainer.Children.Clear();
            ResultsContainer.Children.Add(new Border
            {
                Background = BrushFrom("#1E293B"),
                BorderBrush = BrushFrom("#334155"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(16),
                Child = new TextBlock
                {
                    Text = message,
                    Foreground = BrushFrom("#CBD5E1"),
                    FontSize = 13.5,
                    TextWrapping = TextWrapping.Wrap,
                    FontFamily = new FontFamily("Segoe UI")
                }
            });
            PnlEmptyState.Visibility = Visibility.Collapsed;
            ScrResult.Visibility = Visibility.Visible;
        }

        private void RenderResultCards(DictionaryLookupResult r)
        {
            ResultsContainer.Children.Clear();

            // 1. HERO KARTI: Aranan Kelime + Okunuş + Telaffuz + Birincil Karşılık
            ResultsContainer.Children.Add(BuildHeroCard(r));

            // 2. KELİME TÜRLERİNE GÖRE TÜM ANLAMLAR (İsim, Fiil, Sıfat, Zamir, Zarf...)
            if (r.PosGroups.Count > 0)
            {
                ResultsContainer.Children.Add(BuildPosGroupsCard(r));
            }

            // 3. TANIMLAR (TDK / Free Dictionary / Google)
            if (r.Definitions.Count > 0)
            {
                ResultsContainer.Children.Add(BuildDefinitionsCard(r));
            }

            // 4. ÖRNEK CÜMLELER (Tatoeba Çift Dilli + TDK + FreeDict + Google)
            if (r.Examples.Count > 0)
            {
                ResultsContainer.Children.Add(BuildExamplesCard(r));
            }

            // 5. EŞ ANLAMLILAR & ZIT ANLAMLILAR (Tıklanabilir)
            if (r.Synonyms.Count > 0 || r.Antonyms.Count > 0)
            {
                ResultsContainer.Children.Add(BuildSynonymsAntonymsCard(r));
            }

            // 6. DEYİMLER & ATASÖZLERİ (TDK)
            if (r.Idioms.Count > 0)
            {
                ResultsContainer.Children.Add(BuildIdiomsCard(r));
            }
        }

        private Border BuildHeroCard(DictionaryLookupResult r)
        {
            var stack = new StackPanel();

            // Üst satır: Kelime + Fonetik + Dinle butonu + Dil yönü
            var topGrid = new Grid();
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var wordPanel = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            wordPanel.Children.Add(new TextBlock
            {
                Text = r.Query,
                FontSize = 22,
                FontWeight = FontWeights.Bold,
                Foreground = BrushFrom("#F8FAFC"),
                FontFamily = new FontFamily("Segoe UI"),
                VerticalAlignment = VerticalAlignment.Center
            });

            if (!string.IsNullOrWhiteSpace(r.Phonetic))
            {
                wordPanel.Children.Add(new Border
                {
                    Background = BrushFrom("#1E293B"),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 2, 8, 2),
                    Margin = new Thickness(10, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = r.Phonetic,
                        FontSize = 12.5,
                        Foreground = BrushFrom("#94A3B8"),
                        FontFamily = new FontFamily("Segoe UI")
                    }
                });
            }

            Grid.SetColumn(wordPanel, 0);
            topGrid.Children.Add(wordPanel);

            // Sağda sesli telaffuz butonu (Kaynak kelime)
            var btnSpeakSource = CreateMiniActionButton("🔊 Dinle", $"\"{r.Query}\" telaffuzunu dinle", async () =>
            {
                await SpeechPlaybackService.SpeakAsync(r.Query, r.SourceLang, r.AudioUrl);
            });
            Grid.SetColumn(btnSpeakSource, 1);
            topGrid.Children.Add(btnSpeakSource);

            stack.Children.Add(topGrid);

            // Köken bilgisi (TDK varsa)
            if (!string.IsNullOrWhiteSpace(r.Etymology))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = $"Köken: {r.Etymology}",
                    FontSize = 11.5,
                    Foreground = BrushFrom("#94A3B8"),
                    FontStyle = FontStyles.Italic,
                    Margin = new Thickness(0, 4, 0, 0),
                    FontFamily = new FontFamily("Segoe UI")
                });
            }

            // Birincil karşılık kutusu
            if (!string.IsNullOrWhiteSpace(r.PrimaryTranslation))
            {
                var transGrid = new Grid();
                transGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                transGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var transText = new TextBox
                {
                    Text = r.PrimaryTranslation,
                    IsReadOnly = true,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Foreground = BrushFrom("#38BDF8"),
                    FontSize = 17.5,
                    FontWeight = FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontFamily = new FontFamily("Segoe UI")
                };
                Grid.SetColumn(transText, 0);
                transGrid.Children.Add(transText);

                var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                actions.Children.Add(CreateMiniActionButton("🔊", "Çeviriyi dinle", async () =>
                {
                    await SpeechPlaybackService.SpeakAsync(r.PrimaryTranslation, r.TargetLang);
                }));
                var copyBtn = CreateMiniActionButton("📋", "Birincil çeviriyi kopyala", async () =>
                {
                    await TextService.SetClipboardTextAsync(r.PrimaryTranslation);
                    ActionHandler.ShowNotification?.Invoke("Kopyalandı", r.PrimaryTranslation, "#2ecc71");
                });
                copyBtn.Margin = new Thickness(6, 0, 0, 0);
                actions.Children.Add(copyBtn);

                Grid.SetColumn(actions, 1);
                transGrid.Children.Add(actions);

                stack.Children.Add(new Border
                {
                    Background = BrushFrom("#0F1B33"),
                    BorderBrush = BrushFrom("#1E3A5F"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(12, 8, 10, 8),
                    Margin = new Thickness(0, 10, 0, 0),
                    Child = transGrid
                });
            }

            return new Border
            {
                Background = BrushFrom("#162032"),
                BorderBrush = BrushFrom("#2563EB"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(15, 13, 15, 13),
                Margin = new Thickness(0, 0, 0, 12),
                Child = stack
            };
        }

        private Border BuildPosGroupsCard(DictionaryLookupResult r)
        {
            var container = new StackPanel();
            container.Children.Add(CreateSectionTitle("🏷️ Kelime Türleri & Tüm Anlamlar", "Bir karşılığa tıklayarak panoya kopyalayabilirsin"));

            foreach (var group in r.PosGroups)
            {
                var groupPanel = new StackPanel { Margin = new Thickness(0, 8, 0, 4) };

                // Kelime türü rozeti (İsim, Fiil, Sıfat, Zamir...)
                var posBadge = new Border
                {
                    Background = BrushFrom(group.BadgeColorHex),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(9, 3, 9, 3),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 0, 0, 7),
                    Child = new TextBlock
                    {
                        Text = group.PartOfSpeechTr,
                        FontSize = 11.5,
                        FontWeight = FontWeights.Bold,
                        Foreground = Brushes.White,
                        FontFamily = new FontFamily("Segoe UI")
                    }
                };
                groupPanel.Children.Add(posBadge);

                // Her anlam için temiz satır (Karşılık + ters çeviri nüansı)
                bool hasRichBackTrans = group.Translations.Any(t => t.BackTranslations.Count > 0);
                if (hasRichBackTrans)
                {
                    foreach (var item in group.Translations.Take(8))
                    {
                        var rowGrid = new Grid { Margin = new Thickness(0, 0, 0, 5) };
                        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                        var wordBtn = CreateClickableTermChip(item.Word, "#1E293B", "#334155", "#F8FAFC", async () =>
                        {
                            await TextService.SetClipboardTextAsync(item.Word);
                            ActionHandler.ShowNotification?.Invoke("Kopyalandı", item.Word, "#38bdf8");
                        }, "Panoya kopyalamak için tıkla");
                        Grid.SetColumn(wordBtn, 0);
                        rowGrid.Children.Add(wordBtn);

                        if (item.BackTranslations.Count > 0)
                        {
                            var nuance = new TextBlock
                            {
                                Text = string.Join(", ", item.BackTranslations),
                                FontSize = 12,
                                Foreground = BrushFrom("#94A3B8"),
                                VerticalAlignment = VerticalAlignment.Center,
                                TextWrapping = TextWrapping.Wrap,
                                Margin = new Thickness(10, 0, 0, 0),
                                FontFamily = new FontFamily("Segoe UI")
                            };
                            Grid.SetColumn(nuance, 1);
                            rowGrid.Children.Add(nuance);
                        }

                        groupPanel.Children.Add(rowGrid);
                    }
                }
                else
                {
                    var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
                    foreach (var item in group.Translations.Take(12))
                    {
                        var chip = CreateClickableTermChip(item.Word, "#1E293B", "#334155", "#F8FAFC", async () =>
                        {
                            await TextService.SetClipboardTextAsync(item.Word);
                            ActionHandler.ShowNotification?.Invoke("Kopyalandı", item.Word, "#38bdf8");
                        }, "Panoya kopyalamak için tıkla");
                        chip.Margin = new Thickness(0, 0, 6, 6);
                        wrap.Children.Add(chip);
                    }
                    groupPanel.Children.Add(wrap);
                }

                container.Children.Add(groupPanel);
            }

            return CreateSectionCard(container);
        }

        private Border BuildDefinitionsCard(DictionaryLookupResult r)
        {
            var container = new StackPanel();
            container.Children.Add(CreateSectionTitle("📝 Tanımlar", null));

            int idx = 1;
            foreach (var def in r.Definitions)
            {
                var defPanel = new StackPanel { Margin = new Thickness(0, 7, 0, 2) };

                var headerWrap = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 3) };
                headerWrap.Children.Add(new TextBlock
                {
                    Text = $"{idx++}.",
                    FontSize = 12.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = BrushFrom("#38BDF8"),
                    Margin = new Thickness(0, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    FontFamily = new FontFamily("Segoe UI")
                });

                if (!string.IsNullOrWhiteSpace(def.PartOfSpeechTr))
                {
                    headerWrap.Children.Add(new Border
                    {
                        Background = BrushFrom(FreeDictionaryService.GetPosColorHex(def.PartOfSpeechTr)),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(6, 1, 6, 1),
                        Margin = new Thickness(0, 0, 6, 0),
                        Child = new TextBlock
                        {
                            Text = def.PartOfSpeechTr,
                            FontSize = 10.5,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = Brushes.White,
                            FontFamily = new FontFamily("Segoe UI")
                        }
                    });
                }

                if (!string.IsNullOrWhiteSpace(def.SourceTag))
                {
                    headerWrap.Children.Add(new Border
                    {
                        Background = BrushFrom("#1E293B"),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(5, 1, 5, 1),
                        Child = new TextBlock
                        {
                            Text = def.SourceTag,
                            FontSize = 10,
                            Foreground = BrushFrom("#94A3B8"),
                            FontFamily = new FontFamily("Segoe UI")
                        }
                    });
                }

                defPanel.Children.Add(headerWrap);

                defPanel.Children.Add(new TextBox
                {
                    Text = def.Definition,
                    IsReadOnly = true,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Foreground = BrushFrom("#E2E8F0"),
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(16, 0, 0, 0),
                    FontFamily = new FontFamily("Segoe UI")
                });

                if (!string.IsNullOrWhiteSpace(def.Example))
                {
                    string quote = string.IsNullOrWhiteSpace(def.Author)
                        ? $"\"{def.Example}\""
                        : $"\"{def.Example}\" — {def.Author}";
                    defPanel.Children.Add(new TextBlock
                    {
                        Text = quote,
                        FontSize = 12,
                        FontStyle = FontStyles.Italic,
                        Foreground = BrushFrom("#94A3B8"),
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(18, 3, 0, 0),
                        FontFamily = new FontFamily("Segoe UI")
                    });
                }

                container.Children.Add(defPanel);
            }

            return CreateSectionCard(container);
        }

        private Border BuildExamplesCard(DictionaryLookupResult r)
        {
            var container = new StackPanel();
            container.Children.Add(CreateSectionTitle("💬 Örnek Cümleler", null));

            foreach (var ex in r.Examples)
            {
                var exStack = new StackPanel();

                exStack.Children.Add(new TextBox
                {
                    Text = ex.SourceSentence,
                    IsReadOnly = true,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Foreground = BrushFrom("#F1F5F9"),
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap,
                    FontFamily = new FontFamily("Segoe UI")
                });

                if (!string.IsNullOrWhiteSpace(ex.TargetSentence))
                {
                    exStack.Children.Add(new TextBox
                    {
                        Text = ex.TargetSentence.StartsWith("—") ? ex.TargetSentence : $"→ {ex.TargetSentence}",
                        IsReadOnly = true,
                        Background = Brushes.Transparent,
                        BorderThickness = new Thickness(0),
                        Foreground = BrushFrom("#7DD3FC"),
                        FontSize = 12.5,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 3, 0, 0),
                        FontFamily = new FontFamily("Segoe UI")
                    });
                }

                var exBorder = new Border
                {
                    Background = BrushFrom("#0F172A"),
                    BorderBrush = BrushFrom("#38BDF8"),
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    CornerRadius = new CornerRadius(0, 7, 7, 0),
                    Padding = new Thickness(11, 7, 10, 7),
                    Margin = new Thickness(0, 7, 0, 0),
                    Child = exStack
                };

                container.Children.Add(exBorder);
            }

            return CreateSectionCard(container);
        }

        private Border BuildSynonymsAntonymsCard(DictionaryLookupResult r)
        {
            var container = new StackPanel();

            if (r.Synonyms.Count > 0)
            {
                container.Children.Add(CreateSectionTitle("🔗 Eş Anlamlılar", "Aramak için kelimeye tıkla"));
                var wrap = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 4) };
                foreach (string syn in r.Synonyms)
                {
                    var chip = CreateClickableTermChip(syn, "#172554", "#1D4ED8", "#BFDBFE", () =>
                    {
                        TxtSearch.Text = syn;
                        PerformSearch();
                    }, $"\"{syn}\" kelimesini sözlükte ara");
                    chip.Margin = new Thickness(0, 0, 6, 6);
                    wrap.Children.Add(chip);
                }
                container.Children.Add(wrap);
            }

            if (r.Antonyms.Count > 0)
            {
                var antTitle = CreateSectionTitle("⚡ Zıt Anlamlılar", null);
                antTitle.Margin = new Thickness(0, r.Synonyms.Count > 0 ? 8 : 0, 0, 0);
                container.Children.Add(antTitle);

                var wrap = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 0) };
                foreach (string ant in r.Antonyms)
                {
                    var chip = CreateClickableTermChip(ant, "#451A2B", "#9F1239", "#FECDD3", () =>
                    {
                        TxtSearch.Text = ant;
                        PerformSearch();
                    }, $"\"{ant}\" kelimesini sözlükte ara");
                    chip.Margin = new Thickness(0, 0, 6, 6);
                    wrap.Children.Add(chip);
                }
                container.Children.Add(wrap);
            }

            return CreateSectionCard(container);
        }

        private Border BuildIdiomsCard(DictionaryLookupResult r)
        {
            var container = new StackPanel();
            container.Children.Add(CreateSectionTitle("🪶 Deyimler & Atasözleri (TDK)", null));

            var wrap = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 0) };
            foreach (string idiom in r.Idioms)
            {
                var chip = CreateClickableTermChip(idiom, "#1E293B", "#475569", "#E2E8F0", async () =>
                {
                    await TextService.SetClipboardTextAsync(idiom);
                    ActionHandler.ShowNotification?.Invoke("Kopyalandı", idiom, "#f59e0b");
                }, "Panoya kopyalamak için tıkla");
                chip.Margin = new Thickness(0, 0, 6, 6);
                wrap.Children.Add(chip);
            }
            container.Children.Add(wrap);

            return CreateSectionCard(container);
        }

        private static Border CreateSectionCard(UIElement child)
        {
            return new Border
            {
                Background = BrushFrom("#131D31"),
                BorderBrush = BrushFrom("#24324A"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(14, 11, 14, 12),
                Margin = new Thickness(0, 0, 0, 11),
                Child = child
            };
        }

        private static Grid CreateSectionTitle(string title, string? hint)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var tb = new TextBlock
            {
                Text = title,
                FontSize = 12.5,
                FontWeight = FontWeights.Bold,
                Foreground = BrushFrom("#CBD5E1"),
                FontFamily = new FontFamily("Segoe UI")
            };
            Grid.SetColumn(tb, 0);
            grid.Children.Add(tb);

            if (!string.IsNullOrWhiteSpace(hint))
            {
                var ht = new TextBlock
                {
                    Text = hint,
                    FontSize = 10.5,
                    Foreground = BrushFrom("#64748B"),
                    VerticalAlignment = VerticalAlignment.Center,
                    FontFamily = new FontFamily("Segoe UI")
                };
                Grid.SetColumn(ht, 1);
                grid.Children.Add(ht);
            }

            return grid;
        }

        private Button CreateMiniActionButton(string label, string tooltip, Action onClick)
        {
            var btn = new Button
            {
                Content = label,
                Style = (Style)FindResource("SmallChipButtonStyle"),
                ToolTip = tooltip,
                Padding = new Thickness(8, 4, 8, 4)
            };
            btn.Click += (s, e) => onClick();
            return btn;
        }

        private static Button CreateClickableTermChip(string text, string bgHex, string borderHex, string fgHex, Action onClick, string tooltip)
        {
            var btn = new Button
            {
                Cursor = Cursors.Hand,
                ToolTip = tooltip,
                Background = BrushFrom(bgHex),
                BorderBrush = BrushFrom(borderHex),
                BorderThickness = new Thickness(1),
                Foreground = BrushFrom(fgHex),
                Padding = new Thickness(9, 4, 9, 4),
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                FontFamily = new FontFamily("Segoe UI"),
                Content = text
            };

            var template = new ControlTemplate(typeof(Button));
            var borderFactory = new FrameworkElementFactory(typeof(Border));
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
            borderFactory.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
            borderFactory.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
            borderFactory.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
            borderFactory.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });

            var presenterFactory = new FrameworkElementFactory(typeof(ContentPresenter));
            presenterFactory.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenterFactory.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            borderFactory.AppendChild(presenterFactory);

            template.VisualTree = borderFactory;
            btn.Template = template;

            btn.MouseEnter += (s, e) => btn.Opacity = 0.85;
            btn.MouseLeave += (s, e) => btn.Opacity = 1.0;
            btn.Click += (s, e) => onClick();
            return btn;
        }

        private void AddRecentQuery(string query)
        {
            RecentQueries.RemoveAll(q => q.Equals(query, StringComparison.OrdinalIgnoreCase));
            RecentQueries.Insert(0, query);
            if (RecentQueries.Count > 8) RecentQueries.RemoveAt(RecentQueries.Count - 1);
            RefreshRecentSearchesUI();
        }

        private void RefreshRecentSearchesUI()
        {
            if (RecentSearchesPanel == null || PnlRecentWrapper == null) return;
            RecentSearchesPanel.Children.Clear();

            if (RecentQueries.Count == 0)
            {
                PnlRecentWrapper.Visibility = Visibility.Collapsed;
                return;
            }

            PnlRecentWrapper.Visibility = Visibility.Visible;
            foreach (string q in RecentQueries)
            {
                string captured = q;
                var btn = new Button
                {
                    Content = captured,
                    Style = (Style)FindResource("SmallChipButtonStyle"),
                    Padding = new Thickness(7, 2, 7, 2),
                    FontSize = 11,
                    Margin = new Thickness(0, 0, 5, 3)
                };
                btn.Click += (s, e) =>
                {
                    TxtSearch.Text = captured;
                    PerformSearch();
                };
                RecentSearchesPanel.Children.Add(btn);
            }
        }

        private static SolidColorBrush BrushFrom(string hex)
        {
            try
            {
                return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            }
            catch
            {
                return new SolidColorBrush(Colors.SlateGray);
            }
        }

        private async void BtnCopy_Click(object sender, RoutedEventArgs e)
        {
            string textToCopy = currentResult != null
                ? currentResult.FormatAsPlainText()
                : "";
            if (string.IsNullOrWhiteSpace(textToCopy)) return;

            await TextService.SetClipboardTextAsync(textToCopy);
            TxtCopyLabel.Text = "Kopyalandı! ✓";

            copyResetTimer?.Stop();
            copyResetTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            copyResetTimer.Tick += (s, args) =>
            {
                TxtCopyLabel.Text = "Tümünü Kopyala";
                copyResetTimer.Stop();
            };
            copyResetTimer.Start();
        }

        private void BtnSendToTranslate_Click(object sender, RoutedEventArgs e)
        {
            string text = (TxtSearch.Text ?? "").Trim();
            string src = GetSelectedLangCode(CmbSourceLang, "tr");
            string trg = GetSelectedLangCode(CmbTargetLang, "en");
            ActionHandler.OpenTextTranslateUI?.Invoke(text, src, trg);
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Close();
            }
        }
    }
}
