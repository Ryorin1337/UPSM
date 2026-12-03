using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using UPSM.Core.Binary;
using UPSM.Core.Save;
using Windows.System;

namespace UPSM.App.Views;

public sealed partial class StoryPage : Page
{
    private static readonly string[] Chapter8DisplayNames =
    {
        "Crave Wave",
        "DESTRUCTION 3,2,1",
        "Distorted Fate",
        "Luminescence",
        "Retribution",
        "The Chariot ~REVIIVAL~",
    };

    private static readonly string[] Chapter9Phase1DisplayNames =
    {
        "Implexrough",
        "About The Universe",
        "Evanescent",
        "Exoplanetary Mirage",
        "Entrance to the Chaos",
        "True Home, True World (S6)",
    };

    private static readonly string[] Chapter9Phase2DisplayNames =
    {
        "Ametrine",
        "Petrichor",
        "ハテ",
        "Desultory Signals",
        "Message",
        "What do you want more than a Happy ending?",
    };

    private bool _loading;
    private GameProgressData? _gp;

    public StoryPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            App.Session.StateChanged += OnSessionChanged;
            BindProgress();
        };
        Unloaded += (_, _) => App.Session.StateChanged -= OnSessionChanged;
    }

    private void OnSessionChanged() => DispatcherQueue.TryEnqueue(BindProgress);

    private void BindProgress()
    {
        _loading = true;
        try
        {
            var status = App.Session.Status;
            var gp = App.Session.Workspace.GetCurrentGameProgress();
            _gp = gp;

            if (!status.HasLoadedSave)
            {
                UnsupportedBar.Message = "请先登录 TapTap 账号以载入云存档。";
                UnsupportedBar.IsOpen = true;
                EditorPanel.Visibility = Visibility.Collapsed;
                return;
            }

            if (!status.ProgressSupported || gp is null)
            {
                UnsupportedBar.Message = string.IsNullOrEmpty(status.ProgressError)
                    ? "当前存档不包含可编辑的 gameProgress（或遇到未知新版本结构）。其余分数与解锁不受影响，上传时将原样保留。"
                    : $"检测到 gameProgress 无法解析（{status.ProgressError}），剧情编辑器已自动隐藏，上传时将原样保留原始加密字节。";
                UnsupportedBar.IsOpen = true;
                EditorPanel.Visibility = Visibility.Collapsed;
                return;
            }

            UnsupportedBar.IsOpen = false;
            EditorPanel.Visibility = Visibility.Visible;

            int tier = Math.Clamp(gp.ChallengeModeRank / 100, 0, 5);
            ChallengeTierCombo.SelectedIndex = tier;
            ChallengeLevelBox.Value = gp.ChallengeModeRank % 100;

            Money0Box.Value = gp.Money.Length > 0 ? gp.Money[0] : 0;
            Money1Box.Value = gp.Money.Length > 1 ? gp.Money[1] : 0;
            Money2Box.Value = gp.Money.Length > 2 ? gp.Money[2] : 0;
            Money3Box.Value = gp.Money.Length > 3 ? gp.Money[3] : 0;
            Money4Box.Value = gp.Money.Length > 4 ? gp.Money[4] : 0;

            Ch8Expander.Visibility = Visibility.Visible;
            Ch8BeginToggle.IsOn = (gp.Chapter8UnlockBegin ?? 0) != 0;
            Ch8SecondToggle.IsOn = (gp.Chapter8UnlockSecondPhase ?? 0) != 0;
            Ch8PassedToggle.IsOn = (gp.Chapter8Passed ?? 0) != 0;

            Ch9Expander.Visibility = Visibility.Visible;
            Ch9Phase2Section.Visibility = Visibility.Visible;

            Ch9BeginToggle.IsOn = (gp.Chapter9UnlockBegin ?? 0) != 0;
            Ch9PendingLifeToggle.IsOn = (gp.Chapter9SecretChallengePendingLifeUnlock ?? 0) != 0;
            Ch9P2BeginToggle.IsOn = (gp.Chapter9Phase2Begin ?? 0) != 0;
            Ch9P2PassedToggle.IsOn = (gp.Chapter9Phase2Passed ?? 0) != 0;
            Ch9BaselineToggle.IsOn = (gp.C9BaselineChallengeReached ?? 0) != 0;
            Ch9PasswordBox.Text = gp.Chapter9SecretPassword ?? string.Empty;
            Ch9LifeTierBox.Value = gp.Chapter9SecretChallengeLifeTier ?? 0;
            Ch9SelLifeTierBox.Value = gp.Chapter9SecretChallengeSelectedLifeTier ?? 0;
            Ch9P2StepBox.Value = gp.Chapter9Phase2Step ?? 0;

            LegacyFinishedToggle.IsOn = gp.LegacyChapterFinished != 0;
            CollectionTipToggle.IsOn = gp.AlreadyShowCollectionTip != 0;
            AutoInTipToggle.IsOn = gp.AlreadyShowAutoUnlockInTip != 0;
            FirstRunToggle.IsOn = gp.IsFirstRun != 0;
            CompletedBox.Text = gp.Completed;

            BuildWrappedBitGrid(Ch8SongsPanel, gp.Chapter8SongUnlocked, () => EnsureChapter8(gp).Chapter8SongUnlocked!, Chapter8DisplayNames);
            BuildWrappedBitGrid(Ch9P1SongsPanel, gp.Chapter9SongUnlocked, () => EnsureChapter9Phase1(gp).Chapter9SongUnlocked!, Chapter9Phase1DisplayNames);
            BuildWrappedBitGrid(Ch9P2SongsPanel, gp.Chapter9Phase2SongUnlocked, () => EnsureChapter9Phase2(gp).Chapter9Phase2SongUnlocked!, Chapter9Phase2DisplayNames);
            BuildBitChips(SpasmodicPanel, gp.UnlockFlagOfSpasmodic, () => gp.UnlockFlagOfSpasmodic, LocalBridge.UnlockFlagDiffs);
            BuildBitChips(IgalltaPanel, gp.UnlockFlagOfIgallta, () => gp.UnlockFlagOfIgallta, LocalBridge.UnlockFlagDiffs);
            BuildBitChips(RrharilPanel, gp.UnlockFlagOfRrharil, () => gp.UnlockFlagOfRrharil, LocalBridge.UnlockFlagDiffs);
            BuildBitChips(RandomVerPanel, gp.RandomVersionUnlocked, () => gp.RandomVersionUnlocked ??= new int[6], Enumerable.Range(1, 6).Select(i => $"#{i}").ToArray());
        }
        finally
        {
            _loading = false;
        }
    }

    private void BuildWrappedBitGrid(Grid grid, int[]? currentBits, Func<int[]> ensureBits, IReadOnlyList<string> labels)
    {
        grid.Children.Clear();
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();

        const int columns = 3;
        int count = labels.Count;
        int rows = (count + columns - 1) / columns;

        grid.ColumnSpacing = 8;
        grid.RowSpacing = 8;
        for (int c = 0; c < columns; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r < rows; r++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (int i = 0; i < count; i++)
        {
            int idx = i;
            string fullName = labels[i];
            bool isChecked = currentBits is not null && idx < currentBits.Length && currentBits[idx] != 0;

            var icon = new FontIcon
            {
                Glyph = isChecked ? "\uE73E" : "\uE72E",
                FontSize = 12,
                Opacity = isChecked ? 1.0 : 0.45,
            };
            var label = new TextBlock
            {
                Text = fullName,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var inner = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
            };
            inner.Children.Add(icon);
            inner.Children.Add(label);

            var tb = new ToggleButton
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 8, 12, 8),
                CornerRadius = new CornerRadius(6),
                IsChecked = isChecked,
                Content = inner,
            };
            ToolTipService.SetToolTip(tb, fullName);
            tb.Click += (_, _) =>
            {
                if (_gp is null) return;
                bool nowChecked = tb.IsChecked == true;
                var bits = ensureBits();
                if (idx < bits.Length)
                    bits[idx] = nowChecked ? 1 : 0;
                icon.Glyph = nowChecked ? "\uE73E" : "\uE72E";
                icon.Opacity = nowChecked ? 1.0 : 0.45;
                CommitProgress();
            };
            Grid.SetRow(tb, i / columns);
            Grid.SetColumn(tb, i % columns);
            grid.Children.Add(tb);
        }
    }

    private void BuildBitChips(StackPanel panel, int[]? currentBits, Func<int[]> ensureBits, IReadOnlyList<string> labels)
    {
        panel.Children.Clear();
        for (int i = 0; i < labels.Count; i++)
        {
            int idx = i;
            bool isChecked = currentBits is not null && idx < currentBits.Length && currentBits[idx] != 0;
            var tb = new ToggleButton
            {
                Content = labels[i],
                IsChecked = isChecked,
            };
            tb.Click += (_, _) =>
            {
                if (_gp is null) return;
                var bits = ensureBits();
                if (idx < bits.Length)
                    bits[idx] = tb.IsChecked == true ? 1 : 0;
                CommitProgress();
            };
            panel.Children.Add(tb);
        }
    }

    private static GameProgressData EnsureChapter8(GameProgressData gp)
    {
        gp.RandomVersionUnlocked ??= new int[6];
        gp.Chapter8UnlockBegin ??= 0;
        gp.Chapter8UnlockSecondPhase ??= 0;
        gp.Chapter8Passed ??= 0;
        gp.Chapter8SongUnlocked ??= new int[6];
        return gp;
    }

    private static GameProgressData EnsureChapter9Phase1(GameProgressData gp)
    {
        EnsureChapter8(gp);
        gp.FlagOfSongRecordKeyTakumi ??= new int[3];
        gp.Chapter9UnlockBegin ??= 0;
        gp.Chapter9SecretChallengePendingLifeUnlock ??= 0;
        gp.Chapter9SongUnlocked ??= new int[6];
        gp.Chapter9SecretChallengeLifeTier ??= 0;
        gp.Chapter9SecretChallengeSelectedLifeTier ??= 0;
        gp.Chapter9SecretPassword ??= string.Empty;
        return gp;
    }

    private static GameProgressData EnsureChapter9Phase2(GameProgressData gp)
    {
        EnsureChapter9Phase1(gp);
        gp.Chapter9Phase2SongUnlocked ??= new int[6];
        gp.Chapter9Phase2Begin ??= 0;
        gp.Chapter9Phase2Passed ??= 0;
        gp.C9BaselineChallengeReached ??= 0;
        gp.Chapter9Phase2Step ??= 0;
        return gp;
    }

    private void CommitProgress()
    {
        if (_loading || _gp is null) return;

        int tier = ChallengeTierCombo.SelectedIndex >= 0 ? ChallengeTierCombo.SelectedIndex : 0;
        int lv = double.IsNaN(ChallengeLevelBox.Value) ? 0 : (int)Math.Clamp(ChallengeLevelBox.Value, 0, 99);
        _gp.ChallengeModeRank = tier * 100 + lv;

        _gp.Money[0] = SafeInt(Money0Box);
        _gp.Money[1] = SafeInt(Money1Box);
        _gp.Money[2] = SafeInt(Money2Box);
        _gp.Money[3] = SafeInt(Money3Box);
        _gp.Money[4] = SafeInt(Money4Box);

        if (_gp.Chapter8UnlockBegin is not null) _gp.Chapter8UnlockBegin = Ch8BeginToggle.IsOn ? 1 : 0;
        if (_gp.Chapter8UnlockSecondPhase is not null) _gp.Chapter8UnlockSecondPhase = Ch8SecondToggle.IsOn ? 1 : 0;
        if (_gp.Chapter8Passed is not null) _gp.Chapter8Passed = Ch8PassedToggle.IsOn ? 1 : 0;

        if (_gp.Chapter9UnlockBegin is not null) _gp.Chapter9UnlockBegin = Ch9BeginToggle.IsOn ? 1 : 0;
        if (_gp.Chapter9SecretChallengePendingLifeUnlock is not null) _gp.Chapter9SecretChallengePendingLifeUnlock = Ch9PendingLifeToggle.IsOn ? 1 : 0;
        if (_gp.Chapter9Phase2Begin is not null) _gp.Chapter9Phase2Begin = Ch9P2BeginToggle.IsOn ? 1 : 0;
        if (_gp.Chapter9Phase2Passed is not null) _gp.Chapter9Phase2Passed = Ch9P2PassedToggle.IsOn ? 1 : 0;
        if (_gp.C9BaselineChallengeReached is not null) _gp.C9BaselineChallengeReached = Ch9BaselineToggle.IsOn ? 1 : 0;
        if (_gp.Chapter9SecretPassword is not null) _gp.Chapter9SecretPassword = Ch9PasswordBox.Text;
        if (_gp.Chapter9SecretChallengeLifeTier is not null) _gp.Chapter9SecretChallengeLifeTier = SafeInt(Ch9LifeTierBox, 15);
        if (_gp.Chapter9SecretChallengeSelectedLifeTier is not null) _gp.Chapter9SecretChallengeSelectedLifeTier = SafeInt(Ch9SelLifeTierBox, 15);
        if (_gp.Chapter9Phase2Step is not null) _gp.Chapter9Phase2Step = SafeInt(Ch9P2StepBox, 255);

        _gp.LegacyChapterFinished = LegacyFinishedToggle.IsOn ? 1 : 0;
        _gp.AlreadyShowCollectionTip = CollectionTipToggle.IsOn ? 1 : 0;
        _gp.AlreadyShowAutoUnlockInTip = AutoInTipToggle.IsOn ? 1 : 0;
        _gp.IsFirstRun = FirstRunToggle.IsOn ? 1 : 0;
        _gp.Completed = CompletedBox.Text;

        App.Session.Workspace.UpdateGameProgress(_gp);
        App.Session.NotifyDataMutated();
    }

    private static int SafeInt(NumberBox nb, int max = ushort.MaxValue) =>
        double.IsNaN(nb.Value) ? 0 : (int)Math.Clamp(nb.Value, 0, max);

    private void AnyField_Changed(object sender, SelectionChangedEventArgs e) => CommitProgress();
    private void AnyToggle_Toggled(object sender, RoutedEventArgs e) => CommitProgress();
    private void AnyText_LostFocus(object sender, RoutedEventArgs e) => CommitProgress();
    private void AnyNumber_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args) => CommitProgress();

    private void DefocusInput()
    {
        FocusSink.IsTabStop = true;
        FocusSink.Focus(FocusState.Programmatic);
    }

    private void FocusSink_LostFocus(object sender, RoutedEventArgs e)
    {
        FocusSink.IsTabStop = false;
    }

    private void StoryText_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            CommitProgress();
            DefocusInput();
        }
    }

    private void StoryNumber_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                DefocusInput();
                CommitProgress();
            });
        }
    }

    private void Ch8Toggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading || _gp is null) return;
        EnsureChapter8(_gp);
        CommitProgress();
    }

    private void Ch9P1Toggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading || _gp is null) return;
        EnsureChapter9Phase1(_gp);
        CommitProgress();
    }

    private void Ch9P1Text_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading || _gp is null) return;
        if (_gp.Chapter9SecretPassword is null && string.IsNullOrEmpty(Ch9PasswordBox.Text)) return;
        EnsureChapter9Phase1(_gp);
        CommitProgress();
    }

    private void Ch9P1Text_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            if (!_loading && _gp is not null &&
                (_gp.Chapter9SecretPassword is not null || !string.IsNullOrEmpty(Ch9PasswordBox.Text)))
            {
                EnsureChapter9Phase1(_gp);
                CommitProgress();
            }
            DefocusInput();
        }
    }

    private void Ch9P1Number_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loading || _gp is null) return;
        if (_gp.Chapter9SecretChallengeLifeTier is null &&
            SafeInt(Ch9LifeTierBox, 15) == 0 &&
            SafeInt(Ch9SelLifeTierBox, 15) == 0)
        {
            return;
        }
        EnsureChapter9Phase1(_gp);
        CommitProgress();
    }

    private void Ch9P1Number_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                DefocusInput();
                if (!_loading && _gp is not null &&
                    (_gp.Chapter9SecretChallengeLifeTier is not null ||
                     SafeInt(Ch9LifeTierBox, 15) != 0 ||
                     SafeInt(Ch9SelLifeTierBox, 15) != 0))
                {
                    EnsureChapter9Phase1(_gp);
                    CommitProgress();
                }
            });
        }
    }

    private void Ch9P2Toggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading || _gp is null) return;
        EnsureChapter9Phase2(_gp);
        CommitProgress();
    }

    private void Ch9P2Number_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loading || _gp is null) return;
        if (_gp.Chapter9Phase2Step is null && SafeInt(Ch9P2StepBox, 255) == 0) return;
        EnsureChapter9Phase2(_gp);
        CommitProgress();
    }

    private void Ch9P2Number_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                DefocusInput();
                if (!_loading && _gp is not null &&
                    (_gp.Chapter9Phase2Step is not null || SafeInt(Ch9P2StepBox, 255) != 0))
                {
                    EnsureChapter9Phase2(_gp);
                    CommitProgress();
                }
            });
        }
    }

    private void UnlockAllCh8_Click(object sender, RoutedEventArgs e)
    {
        if (_gp is null) return;
        EnsureChapter8(_gp);
        Array.Fill(_gp.Chapter8SongUnlocked!, 1);
        CommitProgress();
        BindProgress();
    }

    private void UnlockAllCh9P1_Click(object sender, RoutedEventArgs e)
    {
        if (_gp is null) return;
        EnsureChapter9Phase1(_gp);
        Array.Fill(_gp.Chapter9SongUnlocked!, 1);
        CommitProgress();
        BindProgress();
    }

    private void UnlockAllCh9P2_Click(object sender, RoutedEventArgs e)
    {
        if (_gp is null) return;
        EnsureChapter9Phase2(_gp);
        Array.Fill(_gp.Chapter9Phase2SongUnlocked!, 1);
        CommitProgress();
        BindProgress();
    }
}
