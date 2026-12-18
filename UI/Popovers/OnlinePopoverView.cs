using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using KRLZPen.Core.Diagnostics;
using KRLZPen.Core.Localization;
using KRLZPen.Core.Online;

namespace KRLZPen.UI.Popovers;

/// <summary>
/// Fluent Frosted Glass Online Account, Friends & Live Collaborative Screen-Lobby Popover:
/// - Browser Sign-In (Google / Email via secure 127.0.0.1 POST callback) + inline Email/Password sign-in
/// - Profile tag (Name#0000), live incoming lobby invites + friends list
/// - Create / Join live screen-share lobby (joining as guest automatically launches GuestLobbyWindow!)
/// - Full Host Controls: Private room, Lock drawing for all, per-guest Mute / Clear / Kick / Re-invite
/// </summary>
public sealed class OnlinePopoverView : Border
{
    private readonly OnlineAuthService _auth;
    private readonly LobbySyncService _lobby;
    private readonly Window _overlayWindow;
    private readonly Action _onRefreshSelf;
    private readonly Action _onRefreshToolbar;
    private readonly Action? _onGuestLobbyJoined;

    private static string? s_cachedFriendsUid;
    private static IReadOnlyList<OnlineFriend>? s_cachedFriends;
    private static DateTime s_cachedFriendsAtUtc;

    private readonly StackPanel _root;
    private readonly StackPanel _asyncSection = new();
    private TextBlock? _statusText;
    private string _renderedRosterSignature = string.Empty;
    private bool _isUnloaded;

    public OnlinePopoverView(
        OnlineAuthService auth,
        LobbySyncService lobby,
        Window overlayWindow,
        Action onRefreshSelf,
        Action onRefreshToolbar,
        Action? onGuestLobbyJoined = null)
    {
        _auth = auth;
        _lobby = lobby;
        _overlayWindow = overlayWindow;
        _onRefreshSelf = onRefreshSelf;
        _onRefreshToolbar = onRefreshToolbar;
        _onGuestLobbyJoined = onGuestLobbyJoined;

        _root = new StackPanel { Width = 300 };
        BuildUi();
        _renderedRosterSignature = ComputeLobbySignature();

        Loaded += (_, _) =>
        {
            _isUnloaded = false;
            _lobby.LobbyStateChanged -= OnLiveLobbyUpdated;
            _lobby.LobbyStateChanged += OnLiveLobbyUpdated;
            _auth.SessionChanged -= OnAuthSessionChanged;
            _auth.SessionChanged += OnAuthSessionChanged;
        };
        Unloaded += (_, _) =>
        {
            _isUnloaded = true;
            _lobby.LobbyStateChanged -= OnLiveLobbyUpdated;
            _auth.SessionChanged -= OnAuthSessionChanged;
        };

        Child = _root;
    }

    private string ComputeLobbySignature()
    {
        if (!_lobby.IsConnected || _lobby.Meta is null)
            return "disconnected";
        string membersKey = string.Join(",", _lobby.Members.Select(m => $"{m.Uid}:{(_lobby.MutedMap.TryGetValue(m.Uid, out bool b) && b ? 1 : 0)}"));
        string kickedKey = string.Join(",", _lobby.KickedMembers.Select(k => k.Uid));
        return $"{_lobby.Meta.Code}|{_lobby.Meta.IsPrivate}|{_lobby.Meta.GlobalDrawLocked}|{membersKey}|{kickedKey}";
    }

    private void SafeRefreshSelf()
    {
        if (!_isUnloaded && IsLoaded)
            _onRefreshSelf();
    }

    private void OnAuthSessionChanged()
    {
        if (_isUnloaded) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (!_isUnloaded && IsLoaded)
            {
                _onRefreshToolbar();
                _onRefreshSelf();
            }
        });
    }

    private void OnLiveLobbyUpdated()
    {
        if (_isUnloaded)
            return;

        Dispatcher.BeginInvoke(() =>
        {
            if (_isUnloaded || !IsLoaded)
                return;

            string sig = ComputeLobbySignature();
            if (sig == _renderedRosterSignature)
                return;

            _renderedRosterSignature = sig;
            _onRefreshToolbar();
            _onRefreshSelf();
        });
    }

    private void SafeRunAsync(Func<Task> action)
    {
        _ = RunGuardedAsync(action);
    }

    private async Task RunGuardedAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("OnlinePopoverView", ex);
            _ = Dispatcher.BeginInvoke(() => SetStatus(ex.Message, isError: true));
        }
    }

    private void BuildUi()
    {
        _root.Children.Add(PopoverUi.MakeSectionLabel(L.T("online.title")));

        if (!_auth.IsSignedIn)
        {
            BuildSignedOutView();
            return;
        }

        if (_lobby.IsConnected && _lobby.Meta is not null)
        {
            BuildActiveLobbyView();
        }
        else
        {
            BuildSignedInHubView();
        }
    }

    private void BuildSignedOutView()
    {
        var card = new StackPanel();

        card.Children.Add(new TextBlock
        {
            Text = L.T("online.signin_desc"),
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11,
            Foreground = PopoverUi.TextSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        });

        Button? browserBtn = null;
        browserBtn = MakePrimaryButton(
            _auth.IsAwaitingBrowserLogin ? L.T("online.waiting_browser") : L.T("online.signin_browser"),
            () => SafeRunAsync(async () =>
            {
                if (_auth.IsAwaitingBrowserLogin)
                {
                    _auth.CancelBrowserSignIn();
                    SafeRefreshSelf();
                    return;
                }
                if (browserBtn is not null)
                    browserBtn.Content = L.T("online.waiting_browser");
                SetStatus(L.T("online.waiting_browser"), isError: false);
                var (ok, err) = await _auth.SignInViaBrowserAsync();
                if (ok)
                {
                    _onRefreshToolbar();
                    SafeRefreshSelf();
                }
                else
                {
                    if (browserBtn is not null)
                        browserBtn.Content = L.T("online.signin_browser");
                    if (err != "Cancelled")
                        SetStatus(err ?? L.T("online.err_auth"), isError: true);
                }
            }));
        card.Children.Add(browserBtn);

        card.Children.Add(PopoverUi.MakeDivider(new Thickness(0, 8, 0, 8)));

        card.Children.Add(PopoverUi.MakeSubLabel(L.T("online.email_or"), new Thickness(0, 0, 0, 4)));

        var (emailWrap, emailBox) = MakeLabeledInputBox("you@example.com");
        var (passWrap, passBox) = MakeLabeledPasswordBox(L.IsRussian ? "Пароль" : "Password");

        Button? emailBtn = null;
        emailBtn = MakeSecondaryButton(L.T("online.signin_email"), () => SafeRunAsync(async () =>
        {
            if (string.IsNullOrWhiteSpace(emailBox.Text) || string.IsNullOrEmpty(passBox.Password))
            {
                SetStatus(L.T("online.err_empty_creds"), isError: true);
                return;
            }
            if (emailBtn is not null) emailBtn.IsEnabled = false;
            SetStatus("...", isError: false);
            try
            {
                var (ok, err) = await _auth.SignInWithEmailAsync(emailBox.Text, passBox.Password);
                if (ok)
                {
                    _onRefreshToolbar();
                    SafeRefreshSelf();
                }
                else
                {
                    SetStatus(err ?? L.T("online.err_auth"), isError: true);
                }
            }
            finally
            {
                if (emailBtn is not null) emailBtn.IsEnabled = true;
            }
        }));

        card.Children.Add(emailWrap);
        card.Children.Add(passWrap);
        card.Children.Add(emailBtn);

        _statusText = MakeStatusLabel();
        card.Children.Add(_statusText);

        _root.Children.Add(PopoverUi.MakeSectionCard(card));

        var webIcon = IconFactory.MakeStrokePath("M9,2.5 A6.5,6.5 0 1 1 8.99,2.5 Z M2.5,9 L15.5,9 M9,2.5 C11.2,4.8 11.2,13.2 9,15.5 C6.8,13.2 6.8,4.8 9,2.5", PopoverUi.Accent, 14, 1.35);
        _root.Children.Add(PopoverUi.CreateActionRowButton(
            L.T("online.open_web"),
            webIcon,
            () => OpenUrl(OnlineConfig.WebAppUrl),
            trailingText: "krlz-pen.web.app"));
    }

    private void BuildSignedInHubView()
    {
        var session = _auth.CurrentSession!;

        // 1. Account Header Card
        var profileRow = new DockPanel();
        var signOutBtn = PopoverUi.CreatePillToggle(L.T("online.signout"), false, () => SafeRunAsync(async () =>
        {
            // Disconnect cleanly BEFORE nulling the session so RTDB cleanup still has a valid token!
            await _lobby.DisconnectAsync(deleteIfHost: _lobby.IsHost);
            s_cachedFriends = null;
            s_cachedFriendsUid = null;
            _auth.SignOut();
            _onRefreshToolbar();
            _onRefreshSelf();
        }), minWidth: 52);
        signOutBtn.Height = 22;
        DockPanel.SetDock(signOutBtn, Dock.Right);
        profileRow.Children.Add(signOutBtn);

        var copyBtn = PopoverUi.CreatePillToggle(
            L.T("online.copy"),
            false,
            () =>
            {
                try { Clipboard.SetText(session.Handle); } catch { }
                SetStatus(L.T("online.copied"), isError: false);
            },
            tooltip: L.IsRussian ? $"Скопировать тег ({session.Handle})" : $"Copy tag ({session.Handle})",
            minWidth: 50);
        copyBtn.Height = 22;
        copyBtn.Margin = new Thickness(0, 0, 4, 0);
        DockPanel.SetDock(copyBtn, Dock.Right);
        profileRow.Children.Add(copyBtn);

        var nameStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        nameStack.Children.Add(new TextBlock
        {
            Text = session.DisplayName,
            FontFamily = PopoverUi.FluentFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = PopoverUi.TextPrimary
        });
        nameStack.Children.Add(new TextBlock
        {
            Text = session.Handle,
            FontFamily = PopoverUi.FluentFont,
            FontSize = 10.5,
            Foreground = PopoverUi.Accent
        });
        profileRow.Children.Add(nameStack);
        _root.Children.Add(PopoverUi.MakeSectionCard(profileRow, new Thickness(0, 0, 0, 6)));

        // 2. Create Lobby Card
        var createStack = new StackPanel();
        createStack.Children.Add(PopoverUi.MakeSubLabel(L.T("online.create_lobby"), new Thickness(0, 0, 0, 4)));

        var (titleWrap, titleBox) = MakeLabeledInputBox(L.T("online.lobby_title_hint"));
        createStack.Children.Add(titleWrap);

        var privCheck = new CheckBox
        {
            Content = L.T("online.private_only"),
            IsChecked = true,
            Foreground = PopoverUi.TextSecondary,
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11,
            Margin = new Thickness(0, 6, 0, 6)
        };
        createStack.Children.Add(privCheck);

        Button? createBtn = null;
        createBtn = MakePrimaryButton(L.T("online.create_btn"), () => SafeRunAsync(async () =>
        {
            if (createBtn is not null) createBtn.IsEnabled = false;
            SetStatus("...", isError: false);
            try
            {
                var (ok, err) = await _lobby.CreateLobbyAsync(titleBox.Text, privCheck.IsChecked == true);
                if (ok)
                {
                    _onRefreshToolbar();
                    SafeRefreshSelf();
                }
                else
                {
                    SetStatus(err ?? "Error", isError: true);
                }
            }
            finally
            {
                if (createBtn is not null) createBtn.IsEnabled = true;
            }
        }));
        createStack.Children.Add(createBtn);
        _root.Children.Add(PopoverUi.MakeSectionCard(createStack, new Thickness(0, 0, 0, 6)));

        // 3. Join Friend's Lobby by Code (launches dedicated GuestLobbyWindow!)
        var joinStack = new StackPanel();
        joinStack.Children.Add(PopoverUi.MakeSubLabel(L.T("online.join_code"), new Thickness(0, 0, 0, 4)));
        var joinRow = new DockPanel();
        var (codeWrap, codeBox) = MakeLabeledInputBox("AB12CD");
        codeBox.CharacterCasing = CharacterCasing.Upper;
        Button? joinBtn = null;
        joinBtn = MakeSecondaryButton(L.T("online.join_btn"), () => SafeRunAsync(async () =>
        {
            if (joinBtn is not null) joinBtn.IsEnabled = false;
            try
            {
                var (ok, reason) = await _lobby.JoinLobbyAsync(codeBox.Text);
                if (ok)
                {
                    _onRefreshToolbar();
                    if (_lobby.IsGuest && _onGuestLobbyJoined is not null)
                        _onGuestLobbyJoined();
                    else
                        SafeRefreshSelf();
                }
                else
                {
                    SetStatus(TranslateJoinReason(reason), isError: true);
                }
            }
            finally
            {
                if (joinBtn is not null) joinBtn.IsEnabled = true;
            }
        }));
        joinBtn.Width = 74;
        joinBtn.Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(joinBtn, Dock.Right);
        joinRow.Children.Add(joinBtn);
        joinRow.Children.Add(codeWrap);
        joinStack.Children.Add(joinRow);
        _root.Children.Add(PopoverUi.MakeSectionCard(joinStack, new Thickness(0, 0, 0, 6)));

        // 4. Target Monitor Selector
        BuildMonitorPickerCard();

        _statusText = MakeStatusLabel();
        _root.Children.Add(_statusText);

        // 5. Async section for live Lobby Invites + Friends
        _root.Children.Add(_asyncSection);
        _ = LoadInvitesAndFriendsAsync(activeLobbyMode: false);

        var webIcon = IconFactory.MakeStrokePath("M9,2.5 A6.5,6.5 0 1 1 8.99,2.5 Z M2.5,9 L15.5,9 M9,2.5 C11.2,4.8 11.2,13.2 9,15.5 C6.8,13.2 6.8,4.8 9,2.5", PopoverUi.Accent, 14, 1.35);
        _root.Children.Add(PopoverUi.CreateActionRowButton(
            L.T("online.manage_web"),
            webIcon,
            () => OpenUrl(OnlineConfig.WebAppUrl),
            trailingText: "krlz-pen.web.app"));
    }

    private void BuildActiveLobbyView()
    {
        var meta = _lobby.Meta!;
        bool isHost = _lobby.IsHost;

        // 1. Live Lobby Status Card
        var topStack = new StackPanel();
        var headRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var codeBadge = new Border
        {
            Background = PopoverUi.AccentSoft,
            BorderBrush = PopoverUi.Accent,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 2, 6, 2),
            Child = new TextBlock
            {
                Text = meta.Code,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                Foreground = PopoverUi.Accent
            }
        };
        DockPanel.SetDock(codeBadge, Dock.Right);
        headRow.Children.Add(codeBadge);

        var titleStack = new StackPanel();
        titleStack.Children.Add(new TextBlock
        {
            Text = meta.Title,
            FontFamily = PopoverUi.FluentFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = PopoverUi.TextPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = meta.IsPrivate ? L.T("online.badge_private") : L.T("online.badge_open"),
            FontFamily = PopoverUi.FluentFont,
            FontSize = 10,
            Foreground = meta.IsPrivate ? PopoverUi.Accent : PopoverUi.GreenAccent
        });
        headRow.Children.Add(titleStack);
        topStack.Children.Add(headRow);

        var btnRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        btnRow.Children.Add(PopoverUi.CreatePillToggle(L.T("online.copy_code"), false, () =>
        {
            try { Clipboard.SetText(meta.Code); } catch { }
            SetStatus(L.T("online.copied"), isError: false);
        }));
        btnRow.Children.Add(PopoverUi.CreatePillToggle(L.T("online.copy_link"), false, () =>
        {
            try { Clipboard.SetText($"{OnlineConfig.WebAppUrl}/join/{meta.Code}"); } catch { }
            SetStatus(L.T("online.copied"), isError: false);
        }));
        topStack.Children.Add(btnRow);

        topStack.Children.Add(MakePrimaryButton(L.T("online.share_in_browser"), () =>
        {
            OpenUrl($"{OnlineConfig.WebAppUrl}/join/{meta.Code}");
        }));

        _root.Children.Add(PopoverUi.MakeSectionCard(topStack, new Thickness(0, 0, 0, 6)));

        // 2. Target Monitor Picker + Sync My Strokes
        BuildMonitorPickerCard();

        var syncIcon = IconFactory.MakeStrokePath("M3,9 L15,9 M11,5 L15,9 L11,13", _lobby.SyncLocalStrokesToLobby ? PopoverUi.GreenAccent : PopoverUi.TextSecondary, 14, 1.45);
        _root.Children.Add(PopoverUi.CreateActionRowButton(
            L.T("online.sync_mine"),
            syncIcon,
            () =>
            {
                _lobby.SyncLocalStrokesToLobby = !_lobby.SyncLocalStrokesToLobby;
                _onRefreshSelf();
            },
            isActive: _lobby.SyncLocalStrokesToLobby,
            trailingText: _lobby.SyncLocalStrokesToLobby ? L.T("common.on") : L.T("common.off")));

        // 3. Host Moderation Controls
        if (isHost)
        {
            _root.Children.Add(PopoverUi.MakeDivider(new Thickness(0, 5, 0, 5)));
            _root.Children.Add(PopoverUi.MakeSubLabel(L.T("online.host_controls"), new Thickness(2, 0, 0, 3)));

            var lockIcon = IconFactory.CreateLockIcon(meta.IsPrivate ? PopoverUi.Accent : PopoverUi.TextSecondary, meta.IsPrivate, 13);
            _root.Children.Add(PopoverUi.CreateActionRowButton(
                L.T("online.private_only"),
                lockIcon,
                () => SafeRunAsync(async () => { await _lobby.SetPrivacyAsync(!meta.IsPrivate); _onRefreshSelf(); }),
                isActive: meta.IsPrivate,
                trailingText: meta.IsPrivate ? L.T("common.on") : L.T("common.off")));

            var muteAllIcon = IconFactory.MakeStrokePath("M3,3 L15,15 M15,3 L3,15", meta.GlobalDrawLocked ? PopoverUi.Danger : PopoverUi.TextSecondary, 13, 1.5);
            _root.Children.Add(PopoverUi.CreateActionRowButton(
                L.T("online.lock_all"),
                muteAllIcon,
                () => SafeRunAsync(async () => { await _lobby.SetGlobalDrawLockedAsync(!meta.GlobalDrawLocked); _onRefreshSelf(); }),
                isActive: meta.GlobalDrawLocked,
                trailingText: meta.GlobalDrawLocked ? L.T("common.on") : L.T("common.off")));

            var clearIcon = IconFactory.MakeStrokePath("M3.5,5 L14.5,5 M6.5,5 L7,3 L11,3 L11.5,5 M5,5 L5.8,15 L12.2,15 L13,5", PopoverUi.Danger, 13, 1.45);
            _root.Children.Add(PopoverUi.CreateActionRowButton(
                L.T("online.clear_remote"),
                clearIcon,
                () => SafeRunAsync(() => _lobby.ClearAllStrokesAsync())));
        }

        // 4. Participants List
        _root.Children.Add(PopoverUi.MakeDivider(new Thickness(0, 5, 0, 5)));
        _root.Children.Add(PopoverUi.MakeSubLabel($"{L.T("online.participants")} ({_lobby.Members.Count})", new Thickness(2, 0, 0, 3)));

        foreach (var member in _lobby.Members)
        {
            bool memberIsHost = member.Uid == meta.HostUid;
            bool muted = _lobby.MutedMap.TryGetValue(member.Uid, out bool isM) && isM;

            var row = new DockPanel();
            if (isHost && !memberIsHost)
            {
                var actions = new StackPanel { Orientation = Orientation.Horizontal };
                var muteBtn = PopoverUi.CreatePillToggle(muted ? L.T("online.unmute") : L.T("online.mute"), muted, () => SafeRunAsync(async () =>
                {
                    await _lobby.SetMemberMutedAsync(member.Uid, !muted);
                    _onRefreshSelf();
                }), minWidth: 44);
                muteBtn.Height = 22;
                var clearBtn = PopoverUi.CreatePillToggle("✕", false, () => SafeRunAsync(() => _lobby.ClearStrokesByAuthorAsync(member.Uid)), L.T("online.clear_guest"), minWidth: 24);
                clearBtn.Height = 22;
                var kickBtn = PopoverUi.CreatePillToggle(L.T("online.kick"), false, () => SafeRunAsync(async () =>
                {
                    await _lobby.KickMemberAsync(member);
                    _onRefreshSelf();
                }), minWidth: 42);
                kickBtn.Height = 22;
                kickBtn.Foreground = PopoverUi.Danger;

                actions.Children.Add(muteBtn);
                actions.Children.Add(clearBtn);
                actions.Children.Add(kickBtn);
                DockPanel.SetDock(actions, Dock.Right);
                row.Children.Add(actions);
            }

            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var skCol = LobbySyncService.ParseHexColor(member.ColorHex);
            left.Children.Add(new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = PopoverUi.MakeFrozenBrush(Color.FromRgb(skCol.Red, skCol.Green, skCol.Blue)),
                Margin = new Thickness(0, 0, 6, 0)
            });
            left.Children.Add(new TextBlock
            {
                Text = memberIsHost ? $"{member.DisplayName} ({L.T("online.host")})" : member.DisplayName,
                FontFamily = PopoverUi.FluentFont,
                FontSize = 11.5,
                Foreground = muted ? PopoverUi.Danger : PopoverUi.TextPrimary
            });
            row.Children.Add(left);
            _root.Children.Add(PopoverUi.MakeSectionCard(row, new Thickness(0, 2, 0, 2), new Thickness(8, 5, 6, 5)));
        }

        // Kicked Guests list (Host can re-invite directly!)
        if (isHost && _lobby.KickedMembers.Count > 0)
        {
            _root.Children.Add(PopoverUi.MakeDivider(new Thickness(0, 5, 0, 5)));
            _root.Children.Add(PopoverUi.MakeSubLabel(L.IsRussian ? "Кикнутые (можно вернуть)" : "Kicked (can re-invite)", new Thickness(2, 0, 0, 3)));
            foreach (var km in _lobby.KickedMembers)
            {
                var kRow = new DockPanel();
                var reinvBtn = PopoverUi.CreatePillToggle(L.IsRussian ? "Вернуть" : "Re-invite", false, () => SafeRunAsync(async () =>
                {
                    await _lobby.InviteUserByUidAsync(km.Uid, sendFirestoreBanner: true);
                    SetStatus(L.F("online.invited_toast", km.DisplayName), isError: false);
                }), minWidth: 64);
                reinvBtn.Height = 22;
                DockPanel.SetDock(reinvBtn, Dock.Right);
                kRow.Children.Add(reinvBtn);
                kRow.Children.Add(new TextBlock
                {
                    Text = km.DisplayName,
                    FontFamily = PopoverUi.FluentFont,
                    FontSize = 11,
                    Foreground = PopoverUi.Danger,
                    VerticalAlignment = VerticalAlignment.Center
                });
                _root.Children.Add(PopoverUi.MakeSectionCard(kRow, new Thickness(0, 2, 0, 2), new Thickness(8, 5, 6, 5)));
            }
        }

        // 5. Async Invite Friends section (Host only)
        if (isHost)
        {
            _root.Children.Add(_asyncSection);
            _ = LoadInvitesAndFriendsAsync(activeLobbyMode: true);
            _ = _lobby.RefreshKickedListForHostAsync();
        }

        _statusText = MakeStatusLabel();
        _root.Children.Add(_statusText);

        _root.Children.Add(PopoverUi.MakeDivider(new Thickness(0, 6, 0, 6)));

        var leaveIcon = IconFactory.MakeStrokePath("M4.5,4.5 L13.5,13.5 M13.5,4.5 L4.5,13.5", PopoverUi.Danger, 13, 1.6);
        _root.Children.Add(PopoverUi.CreateActionRowButton(
            isHost ? L.T("online.close_lobby") : L.T("online.leave_lobby"),
            leaveIcon,
            () => SafeRunAsync(async () =>
            {
                await _lobby.DisconnectAsync(deleteIfHost: isHost);
                _onRefreshToolbar();
                _onRefreshSelf();
            })));
    }

    private void BuildMonitorPickerCard()
    {
        var monitors = LobbySyncService.EnumerateTargetMonitors(_overlayWindow);
        if (monitors.Count <= 1)
            return;

        var stack = new StackPanel();
        stack.Children.Add(PopoverUi.MakeSubLabel(L.T("online.target_monitor"), new Thickness(0, 0, 0, 4)));
        var wrap = new WrapPanel();
        foreach (var mon in monitors)
        {
            int idx = mon.Index;
            wrap.Children.Add(PopoverUi.CreatePillToggle(
                mon.Label,
                _lobby.TargetMonitorIndex == idx,
                () =>
                {
                    _lobby.TargetMonitorIndex = idx;
                    _onRefreshSelf();
                }));
        }
        stack.Children.Add(wrap);
        _root.Children.Add(PopoverUi.MakeSectionCard(stack, new Thickness(0, 0, 0, 6)));
    }

    private async Task<IReadOnlyList<OnlineFriend>> GetFriendsCachedAsync(bool forceRefresh = false)
    {
        string? uid = _auth.CurrentSession?.Uid;
        if (!forceRefresh &&
            !string.IsNullOrEmpty(uid) &&
            s_cachedFriends is not null &&
            string.Equals(s_cachedFriendsUid, uid, StringComparison.Ordinal) &&
            (DateTime.UtcNow - s_cachedFriendsAtUtc).TotalSeconds < 20.0)
        {
            return s_cachedFriends;
        }

        var fetched = await _auth.FetchFriendsAsync();
        s_cachedFriendsUid = uid;
        s_cachedFriends = fetched;
        s_cachedFriendsAtUtc = DateTime.UtcNow;
        return fetched;
    }

    private async Task LoadInvitesAndFriendsAsync(bool activeLobbyMode)
    {
        try
        {
            if (activeLobbyMode)
            {
                var friends = await GetFriendsCachedAsync();
                if (_isUnloaded) return;
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_isUnloaded) return;
                    _asyncSection.Children.Clear();
                    if (friends.Count == 0) return;

                    _asyncSection.Children.Add(PopoverUi.MakeDivider(new Thickness(0, 5, 0, 5)));
                    _asyncSection.Children.Add(PopoverUi.MakeSubLabel(L.T("online.invite_friends"), new Thickness(2, 0, 0, 3)));

                    foreach (var fr in friends)
                    {
                        bool inLobby = _lobby.Members.Any(m => m.Uid == fr.Uid);
                        var row = new DockPanel();
                        var invBtn = PopoverUi.CreatePillToggle(
                            inLobby ? L.T("online.in_lobby") : L.T("online.invite"),
                            false,
                            () => SafeRunAsync(async () =>
                            {
                                bool sent = await _lobby.InviteFriendAsync(fr);
                                SetStatus(sent ? L.F("online.invited_toast", fr.DisplayName) : "Error", !sent);
                            }),
                            minWidth: 58);
                        invBtn.Height = 22;
                        invBtn.IsEnabled = !inLobby;
                        DockPanel.SetDock(invBtn, Dock.Right);
                        row.Children.Add(invBtn);

                        row.Children.Add(new TextBlock
                        {
                            Text = fr.Handle,
                            FontFamily = PopoverUi.FluentFont,
                            FontSize = 11,
                            Foreground = PopoverUi.TextSecondary,
                            VerticalAlignment = VerticalAlignment.Center
                        });
                        _asyncSection.Children.Add(PopoverUi.MakeSectionCard(row, new Thickness(0, 2, 0, 2), new Thickness(8, 5, 6, 5)));
                    }
                });
            }
            else
            {
                var invitesTask = _auth.FetchLobbyInvitesAsync();
                var friendsTask = GetFriendsCachedAsync();
                await Task.WhenAll(invitesTask, friendsTask);
                if (_isUnloaded) return;

                var invites = invitesTask.Result;
                var friends = friendsTask.Result;

                await Dispatcher.InvokeAsync(() =>
                {
                    if (_isUnloaded) return;
                    _asyncSection.Children.Clear();

                    if (invites.Count > 0)
                    {
                        _asyncSection.Children.Add(PopoverUi.MakeSubLabel(L.T("online.incoming_invites"), new Thickness(2, 4, 0, 3)));
                        foreach (var inv in invites)
                        {
                            var row = new DockPanel();
                            var actions = new StackPanel { Orientation = Orientation.Horizontal };
                            Button? invJoinBtn = null;
                            invJoinBtn = PopoverUi.CreatePillToggle(L.T("online.join_btn"), true, () => SafeRunAsync(async () =>
                            {
                                if (invJoinBtn is not null) invJoinBtn.IsEnabled = false;
                                try
                                {
                                    var (ok, reason) = await _lobby.JoinLobbyAsync(inv.LobbyCode);
                                    if (ok)
                                    {
                                        await _auth.DismissLobbyInviteAsync(inv.InviteId);
                                        _onRefreshToolbar();
                                        if (_lobby.IsGuest && _onGuestLobbyJoined is not null)
                                            _onGuestLobbyJoined();
                                        else
                                            SafeRefreshSelf();
                                    }
                                    else
                                    {
                                        SetStatus(TranslateJoinReason(reason), isError: true);
                                    }
                                }
                                finally
                                {
                                    if (invJoinBtn is not null) invJoinBtn.IsEnabled = true;
                                }
                            }), minWidth: 46);
                            invJoinBtn.Height = 22;
                            var joinBtn = invJoinBtn;

                            var dismissBtn = PopoverUi.CreatePillToggle("✕", false, () => SafeRunAsync(async () =>
                            {
                                await _auth.DismissLobbyInviteAsync(inv.InviteId);
                                _onRefreshSelf();
                            }), minWidth: 24);
                            dismissBtn.Height = 22;

                            actions.Children.Add(joinBtn);
                            actions.Children.Add(dismissBtn);
                            DockPanel.SetDock(actions, Dock.Right);
                            row.Children.Add(actions);

                            var info = new StackPanel();
                            info.Children.Add(new TextBlock
                            {
                                Text = $"{inv.HostName} → {inv.LobbyCode}",
                                FontFamily = PopoverUi.FluentFont,
                                FontSize = 11,
                                FontWeight = FontWeights.SemiBold,
                                Foreground = PopoverUi.TextPrimary
                            });
                            info.Children.Add(new TextBlock
                            {
                                Text = inv.LobbyTitle,
                                FontFamily = PopoverUi.FluentFont,
                                FontSize = 10,
                                Foreground = PopoverUi.TextMuted
                            });
                            row.Children.Add(info);
                            _asyncSection.Children.Add(PopoverUi.MakeSectionCard(row, new Thickness(0, 2, 0, 4), new Thickness(8, 6, 6, 6)));
                        }
                    }

                    if (friends.Count > 0)
                    {
                        _asyncSection.Children.Add(PopoverUi.MakeSubLabel(
                            L.IsRussian ? $"Друзья ({friends.Count})" : $"Friends ({friends.Count})",
                            new Thickness(2, 6, 0, 3)));
                        foreach (var fr in friends.Take(6))
                        {
                            var fRow = new TextBlock
                            {
                                Text = $"• {fr.DisplayName}  ({fr.Handle})",
                                FontFamily = PopoverUi.FluentFont,
                                FontSize = 11,
                                Foreground = PopoverUi.TextSecondary,
                                Margin = new Thickness(4, 1, 0, 2)
                            };
                            _asyncSection.Children.Add(fRow);
                        }
                    }
                });
            }
        }
        catch
        {
            // Ignore transient network errors in background popover fetch
        }
    }

    private void SetStatus(string message, bool isError)
    {
        if (_statusText is null) return;
        _statusText.Text = message;
        _statusText.Foreground = isError ? PopoverUi.Danger : PopoverUi.GreenAccent;
        _statusText.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private string TranslateJoinReason(string? reason) => reason switch
    {
        "kicked" => L.T("online.err_kicked"),
        "private_no_invite" or "private_or_not_found" => L.T("online.err_private"),
        _ => L.T("online.err_not_found")
    };

    private static (Grid Container, TextBox Box) MakeLabeledInputBox(string placeholder)
    {
        var grid = new Grid();
        var tb = new TextBox
        {
            Height = 28,
            Padding = new Thickness(7, 4, 7, 4),
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11.5,
            Background = PopoverUi.SurfaceSubtle,
            Foreground = PopoverUi.TextPrimary,
            CaretBrush = PopoverUi.Accent,
            BorderBrush = PopoverUi.BorderSubtle,
            BorderThickness = new Thickness(1)
        };
        var hint = new TextBlock
        {
            Text = placeholder,
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11,
            Foreground = PopoverUi.TextMuted,
            Margin = new Thickness(9, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        tb.TextChanged += (_, _) => hint.Visibility = string.IsNullOrEmpty(tb.Text) ? Visibility.Visible : Visibility.Collapsed;
        grid.Children.Add(tb);
        grid.Children.Add(hint);
        return (grid, tb);
    }

    private static (Grid Container, PasswordBox Box) MakeLabeledPasswordBox(string placeholder)
    {
        var grid = new Grid { Margin = new Thickness(0, 4, 0, 6) };
        var pb = new PasswordBox
        {
            Height = 28,
            Padding = new Thickness(7, 4, 7, 4),
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11.5,
            Background = PopoverUi.SurfaceSubtle,
            Foreground = PopoverUi.TextPrimary,
            CaretBrush = PopoverUi.Accent,
            BorderBrush = PopoverUi.BorderSubtle,
            BorderThickness = new Thickness(1)
        };
        var hint = new TextBlock
        {
            Text = placeholder,
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11,
            Foreground = PopoverUi.TextMuted,
            Margin = new Thickness(9, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        pb.PasswordChanged += (_, _) => hint.Visibility = pb.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        grid.Children.Add(pb);
        grid.Children.Add(hint);
        return (grid, pb);
    }

    private static TextBlock MakeStatusLabel() => new()
    {
        FontFamily = PopoverUi.FluentFont,
        FontSize = 10.5,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(2, 5, 2, 2),
        Visibility = Visibility.Collapsed
    };

    private static Button MakePrimaryButton(string label, Action onClick)
    {
        var btn = new Button
        {
            Height = 30,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Cursor = Cursors.Hand,
            Focusable = false,
            Background = PopoverUi.AccentSoft,
            BorderBrush = PopoverUi.Accent,
            BorderThickness = new Thickness(1),
            Foreground = PopoverUi.TextPrimary,
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Content = label,
            Template = PopoverUi.BuildRoundedButtonTemplate(7)
        };
        FluentDockProps.SetIsActiveTool(btn, true);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static Button MakeSecondaryButton(string label, Action onClick)
    {
        var btn = new Button
        {
            Height = 28,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Cursor = Cursors.Hand,
            Focusable = false,
            Background = PopoverUi.SurfaceSubtle,
            BorderBrush = PopoverUi.BorderSubtle,
            BorderThickness = new Thickness(1),
            Foreground = PopoverUi.TextPrimary,
            FontFamily = PopoverUi.FluentFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Content = label,
            Template = PopoverUi.BuildRoundedButtonTemplate(7)
        };
        FluentDockProps.SetIsActiveTool(btn, true);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static void OpenUrl(string url)
    {
        try
        {
            if (AuthorSignatureWindow.IsSafeExternalUrl(url))
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }
}
