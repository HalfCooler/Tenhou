#include "offline_lobby_view.hpp"
#include "monotonic_clock.hpp"
#include "original_button.hpp"
#include "background.hpp"
#include "network_protocol.hpp"
#include "window_layout.hpp"
#include "win32_utf.hpp"
#include <commctrl.h>
#include <commdlg.h>
#include <shellapi.h>
#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <numeric>
#include <stdexcept>

namespace tenhou {
    namespace {
        using Label = TextLabelKey;
        constexpr wchar_t kViewport[] = L"TENHOU_REBUILD_OFFLINE_VIEW";
        constexpr wchar_t kPanel[] = L"TENHOU_REBUILD_OFFLINE_LOBBY";
        constexpr wchar_t kCertificate[] = L"TENHOU_REBUILD_CERTIFICATION";
        constexpr UINT_PTR kCertificateTimer = 0x69;
        constexpr int kPanelWidth = 590, kPanelHeight = 430;
        constexpr unsigned kOuter = 0xFA4, kTier = 0xC00, kQueue = 0xFAF;
        constexpr unsigned kContestReserve = 0xFBB, kContestRegister = 0xFBC;
        constexpr unsigned kPractice = 0xFBD, kMenu = 0xFBE, kCancel = IDCANCEL;
        constexpr unsigned kLifetime = 0xFC0, kMonthly = 0xFC1, kProfileExport = 0xE104, kHistory = 200;
        constexpr UINT_PTR kClockTimer = 0x65, kRulesTimer = 0x66, kMoveTimer = 0x68;
        constexpr COLORREF kInk = RGB(32, 32, 32), kMuted = RGB(95, 95, 95), kAccent = RGB(28, 77, 124);
        constexpr COLORREF kProfileInk = RGB(0, 0, 0), kProfileDisabled = RGB(170, 170, 170),
            kProfileSubheader = RGB(136, 136, 136), kProfileLine = RGB(204, 204, 204);
        constexpr Label kTabs[]{Label::lobby_ranked, Label::lobby_parlor, Label::lobby_observe,
                                 Label::lobby_replays, Label::lobby_help, Label::lobby_toutenkou};
        constexpr int kTabWidths[]{52, 55, 46, 46, 46, 45};
        constexpr Label kTiers[]{Label::lobby_general, Label::lobby_advanced, Label::lobby_special, Label::lobby_phoenix};
        constexpr Label kRequirements[]{Label::lobby_general_limit, Label::lobby_advanced_limit,
                                        Label::lobby_special_limit, Label::lobby_phoenix_limit};
        constexpr Label kRows[]{Label::lobby_no_tanyao, Label::lobby_red, Label::lobby_fast,
                                Label::lobby_light, Label::lobby_three_red, Label::lobby_three_fast};
        constexpr Label kParlorRows[]{Label::lobby_parlor_0, Label::lobby_parlor_2, Label::lobby_parlor_5,
                                      Label::lobby_parlor_three};
        constexpr Label kEvents[]{Label::lobby_event_one, Label::lobby_event_two, Label::lobby_event_three};
        constexpr const char *kPrivateProfileKeys[]{"PFPV4", "PFPV3"};

        const wchar_t *Text(Label label) {
            static const auto table = [] {
                std::array<std::wstring, std::size(kTextLabels)> wide{};
                for (std::size_t i = 0; i < wide.size(); ++i)
                    wide[i] = Utf8ToWide(kTextLabels[i].label);
                return wide;
            }();
            return table[static_cast<std::size_t>(label)].c_str();
        }

        void Draw(const HDC dc, const std::wstring_view text, RECT rect, const UINT flags = DT_LEFT, const COLORREF color = kInk) {
            SetTextColor(dc, color);
            DrawTextW(dc, text.data(), static_cast<int>(text.size()), &rect,
                      DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX | DT_END_ELLIPSIS | flags);
        }

        void Draw(const HDC dc, const std::string_view text, const RECT rect, const UINT flags = DT_LEFT, const COLORREF color = kInk) {
            Draw(dc, Utf8ToWide(text), rect, flags, color);
        }

        void Line(const HDC dc, const RECT rect) { FillRect(dc, &rect, GetSysColorBrush(COLOR_3DLIGHT)); }

        void ProfileLine(const HDC dc, const int x1, const int y1, const int x2, const int y2, const COLORREF color = kProfileLine) {
            const HPEN pen = CreatePen(PS_SOLID, 1, color);
            const auto old = SelectObject(dc, pen);
            MoveToEx(dc, x1, y1, nullptr);
            LineTo(dc, x2, y2);
            SelectObject(dc, old);
            DeleteObject(pen);
        }

        bool FindPngEncoder(CLSID &clsid) {
            UINT count = 0, size = 0;
            if (Gdiplus::GetImageEncodersSize(&count, &size) != Gdiplus::Ok || !size) return false;
            std::vector<BYTE> storage(size);
            auto *encoders = reinterpret_cast<Gdiplus::ImageCodecInfo *>(storage.data());
            if (Gdiplus::GetImageEncoders(count, size, encoders) != Gdiplus::Ok) return false;
            for (UINT i = 0; i < count; ++i) {
                if (encoders[i].MimeType && std::wcscmp(encoders[i].MimeType, L"image/png") == 0) {
                    clsid = encoders[i].Clsid;
                    return true;
                }
            }
            return false;
        }

        RECT QueueBounds(const unsigned slot) {
            constexpr int row_y[]{52, 79, 106, 133, 165, 192};
            const int x = slot % 2 == 0 ? 130 : 220;
            const int y = 120 + row_y[slot / 2];
            return {x, y, x + 40, y + 20};
        }

        std::wstring Decimal(const int value, const std::size_t decimals) {
            auto digits = std::to_wstring(std::abs(value));
            if (digits.size() <= decimals) digits.insert(0, decimals + 1 - digits.size(), L'0');
            digits.insert(digits.size() - decimals, 1, L'.');
            return value < 0 ? L"-" + digits : digits;
        }

        void MenuItem(const HMENU menu, const UINT id, const Label label, const UINT flags = MF_ENABLED) {
            AppendMenuW(menu, MF_STRING | flags, id, Text(label));
        }

        UINT Popup(const HMENU menu, const HWND button, const HWND owner) {
            RECT anchor{};
            GetWindowRect(button, &anchor);
            const auto command = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_NONOTIFY | TPM_LEFTALIGN,
                                                  anchor.left, anchor.bottom, owner, nullptr);
            DestroyMenu(menu);
            return command;
        }

        struct RoomNumberDialog {
            std::string result;

            static INT_PTR CALLBACK Procedure(const HWND dialog, const UINT message, const WPARAM wparam, const LPARAM lparam) {
                constexpr int kEdit = 100, kPrompt = 101;
                if (message == WM_INITDIALOG) {
                    SetWindowLongPtrW(dialog, DWLP_USER, lparam);
                    const auto add = [&](const wchar_t *type, const Label label, const int id, const DWORD style, RECT bounds) {
                        MapDialogRect(dialog, &bounds);
                        const HWND child = CreateWindowExW(0, type, id == kEdit ? L"" : Text(label),
                            WS_CHILD | WS_VISIBLE | style, bounds.left, bounds.top,
                            bounds.right - bounds.left, bounds.bottom - bounds.top, dialog,
                            reinterpret_cast<HMENU>(static_cast<INT_PTR>(id)), GetModuleHandleW(nullptr), nullptr);
                        SendMessageW(child, WM_SETFONT, SendMessageW(dialog, WM_GETFONT, 0, 0), 0);
                    };
                    add(L"STATIC", Label::lobby_number_prompt, kPrompt, 0, {12, 12, 212, 31});
                    add(L"EDIT", Label::lobby_enter_number, kEdit, WS_TABSTOP | WS_BORDER | ES_AUTOHSCROLL,
                        {12, 34, 212, 51});
                    add(L"BUTTON", Label::lobby_confirm, IDOK, WS_TABSTOP | BS_DEFPUSHBUTTON, {95, 61, 151, 79});
                    add(L"BUTTON", Label::lobby_cancel, IDCANCEL, WS_TABSTOP, {156, 61, 212, 79});
                    SendDlgItemMessageW(dialog, kEdit, EM_LIMITTEXT, 32, 0);
                    RECT owner{}, bounds{};
                    GetWindowRect(GetWindow(dialog, GW_OWNER), &owner);
                    GetWindowRect(dialog, &bounds);
                    SetWindowPos(dialog, nullptr, (owner.left + owner.right - (bounds.right - bounds.left)) / 2,
                                 (owner.top + owner.bottom - (bounds.bottom - bounds.top)) / 2,
                                 0, 0, SWP_NOZORDER | SWP_NOSIZE | SWP_NOACTIVATE);
                    PostMessageW(dialog, WM_NEXTDLGCTL, reinterpret_cast<WPARAM>(GetDlgItem(dialog, kEdit)), TRUE);
                    return FALSE;
                }
                if (message != WM_COMMAND) return FALSE;
                if (LOWORD(wparam) == IDCANCEL) { EndDialog(dialog, IDCANCEL); return TRUE; }
                if (LOWORD(wparam) != IDOK) return FALSE;
                wchar_t value[33]{};
                GetDlgItemTextW(dialog, kEdit, value, static_cast<int>(std::size(value)));
                if (auto room = LobbyNumber(WideToUtf8(value))) {
                    reinterpret_cast<RoomNumberDialog *>(GetWindowLongPtrW(dialog, DWLP_USER))->result = std::move(*room);
                    EndDialog(dialog, IDOK);
                } else {
                    SetDlgItemTextW(dialog, kPrompt, Text(Label::lobby_number_invalid));
                    SetFocus(GetDlgItem(dialog, kEdit));
                    SendDlgItemMessageW(dialog, kEdit, EM_SETSEL, 0, -1);
                }
                return TRUE;
            }

            static std::string Show(const HWND owner) {
                RoomNumberDialog state;
                const std::wstring title = Text(Label::lobby_enter_number), font = kOriginalUiFace;
                DLGTEMPLATE header{};
                header.style = WS_POPUP | WS_SYSMENU | WS_CAPTION | DS_MODALFRAME | DS_SETFONT;
                header.cx = 224;
                header.cy = 89;
                constexpr auto header_words = (sizeof(header) + sizeof(WORD) - 1) / sizeof(WORD);
                std::vector<WORD> buffer(header_words + 2 + title.size() + 1 + 1 + font.size() + 1, 0);
                std::memcpy(buffer.data(), &header, sizeof(header));
                auto *cursor = buffer.data() + header_words + 2;
                std::memcpy(cursor, title.c_str(), (title.size() + 1) * sizeof(wchar_t));
                cursor += title.size() + 1;
                *cursor++ = 9;
                std::memcpy(cursor, font.c_str(), (font.size() + 1) * sizeof(wchar_t));
                if (DialogBoxIndirectParamW(GetModuleHandleW(nullptr), reinterpret_cast<const DLGTEMPLATE *>(buffer.data()),
                    owner, Procedure, reinterpret_cast<LPARAM>(&state)) == -1)
                    throw std::runtime_error("Cannot create room number dialog");
                return state.result;
            }
        };
    }

    OfflineLobbyView::OfflineLobbyView(const HWND parent, std::filesystem::path config, std::function<void(Action)> action,
                                       std::function<void(const std::string &)> log, Submit submit)
        : config_(std::move(config)), action_(std::move(action)), log_(std::move(log)),
          submit_(std::move(submit)), parent_(parent) {
        vm_.SetMode(false, static_cast<bool>(submit_));
        const auto instance = GetModuleHandleW(nullptr);
        try {
            for (const auto *name: {kViewport, kPanel, kCertificate}) {
                WNDCLASSW wc{};
                wc.hInstance = instance;
                wc.lpfnWndProc = Procedure;
                wc.lpszClassName = name;
                wc.hCursor = LoadCursor(nullptr, IDC_ARROW);
                if (!RegisterClassW(&wc) && GetLastError() != ERROR_CLASS_ALREADY_EXISTS)
                    throw std::runtime_error("Cannot register offline lobby window");
            }
            font_ = CreateOriginalUiFont();
            viewport_ = CreateWindowExW(WS_EX_CONTROLPARENT, kViewport, L"", WS_CHILD | WS_CLIPCHILDREN,
                                        0, 0, 0, 0, parent_, nullptr, instance, this);
            if (!viewport_ || !font_) throw std::runtime_error("Cannot create offline lobby viewport");
            panel_ = CreateWindowExW(WS_EX_CONTROLPARENT, kPanel, Text(submit_ ? Label::lobby_service : Label::lobby_offline),
                WS_CHILD | WS_CLIPCHILDREN | WS_VISIBLE, 0, 0, kPanelWidth, kPanelHeight,
                viewport_, nullptr, instance, this);
            if (!panel_) throw std::runtime_error("Cannot create offline lobby panel");
            certificate_ = CreateWindowExW(WS_EX_CONTROLPARENT, kCertificate, L"认定",
                WS_CHILD | WS_CLIPCHILDREN | WS_CLIPSIBLINGS, 0, 0, 0, 0, viewport_,
                reinterpret_cast<HMENU>(0xbc0), instance, this);
            if (!certificate_) throw std::runtime_error("Cannot create certification window");
            certificate_ok_ = CreateWindowExW(0, L"BUTTON", L"确定", WS_CHILD | WS_TABSTOP | BS_OWNERDRAW,
                0, 0, 0, 0, certificate_, reinterpret_cast<HMENU>(IDOK), instance, nullptr);
            if (!certificate_ok_) throw std::runtime_error("Cannot create certification button");
            SendMessageW(certificate_ok_, WM_SETFONT, reinterpret_cast<WPARAM>(font_), FALSE);
            int x = 30;
            for (unsigned i = 0; i < std::size(kTabs); ++i) {
                AddButton(kOuter + i, {x, 98, x + kTabWidths[i], 120}, kTabs[i]);
                x += kTabWidths[i];
            }
            for (unsigned i = 0; i < std::size(kTiers); ++i) {
                const LONG left = 40 + static_cast<LONG>(i) * 36;
                AddButton(kTier + i, {left, 124, left + 36, 145}, kTiers[i]);
            }
            for (unsigned i = 0; i < kRankedSlots; ++i) AddButton(kQueue + i, QueueBounds(i), Label::lobby_reserve);
            AddButton(kContestRegister, {210, 306, 286, 326}, Label::lobby_register);
            AddButton(kContestReserve, {210, 306, 286, 326}, Label::lobby_reserve);
            AddButton(kMenu, {90, 365, 148, 385}, Label::lobby_menu);
            AddButton(kPractice, {149, 365, 207, 385}, Label::lobby_practice);
            AddButton(kCancel, {208, 365, 255, 385}, Label::lobby_cancel);
            AddButton(kLifetime, {335, 60, 555, 80}, Label::lobby_lifetime);
            AddButton(kMonthly, {335, 195, 555, 215}, Label::lobby_month);
            // Exact WC_LOBBY_PROF 0042a736..0042a79c & WC_ITEM_BTN 113020..113041: 17x10 at (320+235-17, 30).
            AddButton(kProfileExport, {538, 30, 555, 40}, Label::lobby_profile_copy_text);
            SetWindowTextW(buttons_.at(kProfileExport), L"");
            LoadProfilePreferences();
            toutenkou_ = std::filesystem::is_regular_file(config_.parent_path() / L"toutenkou.test");
            Refresh();
        } catch (...) {
            if (viewport_) DestroyWindow(viewport_);
            if (font_) DeleteObject(font_);
            throw;
        }
    }

    OfflineLobbyView::~OfflineLobbyView() {
        viewport_surface_.Reset();
        panel_surface_.Reset();
        certificate_surface_.Reset();
        if (IsWindow(viewport_)) DestroyWindow(viewport_);
        DeleteObject(font_);
    }

    void OfflineLobbyView::AddButton(unsigned id, const RECT bounds, const Label label) {
        const HWND button = CreateWindowExW(0, L"BUTTON", Text(label), WS_CHILD | WS_TABSTOP | BS_OWNERDRAW,
            bounds.left, bounds.top, bounds.right - bounds.left, bounds.bottom - bounds.top, panel_,
            reinterpret_cast<HMENU>(static_cast<UINT_PTR>(id)), GetModuleHandleW(nullptr), nullptr);
        if (!button || !SetWindowSubclass(button, ButtonProcedure, 1, reinterpret_cast<DWORD_PTR>(this)))
            throw std::runtime_error("Cannot create offline lobby control");
        SendMessageW(button, WM_SETFONT, reinterpret_cast<WPARAM>(font_), FALSE);
        buttons_.emplace(id, button);
    }

    void OfflineLobbyView::ConfigureArtwork(const std::filesystem::path &resources, const int canvas_width) {
        certificate_scale_ = canvas_width == 1024 ? 1.f : 1.4f;
        certificate_width_ = static_cast<int>(580 * certificate_scale_);
        certificate_height_ = static_cast<int>(470 * certificate_scale_);
        RECT client{};
        GetClientRect(viewport_, &client);
        Resize(client.right, client.bottom);
        artwork_.Configure(resources, kDefaultClientWidth);
        const auto &frame = artwork_.Get(592);
        if (frame.width <= 0 || frame.height <= 0 || frame.bgra.empty())
            throw std::runtime_error("Original lobby frame dimensions changed");
        background_ = BuildPreferredBackground(resources, config_, kDefaultClientWidth, kDefaultClientHeight,
                                               ClientPreferences::Load(config_));
        log_("OFFLINE LOBBY frame=592 size=" + std::to_string(frame.width) + "x" + std::to_string(frame.height));
        InvalidateRect(viewport_, nullptr, FALSE);
        InvalidateRect(panel_, nullptr, FALSE);
    }

    void OfflineLobbyView::Resize(const int width, const int height) const
    {
        MoveWindow(viewport_, 0, 0, width, height, TRUE);
        SetWindowPos(certificate_, HWND_TOP, (width - certificate_width_) / 2, (height - certificate_height_) / 2,
                     certificate_width_, certificate_height_, SWP_NOACTIVATE);
        HDC dc = GetDC(certificate_ok_);
        auto old = SelectObject(dc, font_);
        SIZE size{};
        GetTextExtentPoint32W(dc, L"确定", 2, &size);
        SelectObject(dc, old);
        ReleaseDC(certificate_ok_, dc);
        const int button_width = size.cx + 16 + static_cast<int>(10 * certificate_scale_);
        MoveWindow(certificate_ok_, (certificate_width_ - (size.cx + 16)) / 2,
                   certificate_height_ - static_cast<int>(60 * certificate_scale_), button_width,
                   size.cy + 8 + static_cast<int>(2 * certificate_scale_), TRUE);
        MoveWindow(panel_, (width - kPanelWidth) / 2, (height - kPanelHeight) / 2, kPanelWidth, kPanelHeight, TRUE);
    }

    void OfflineLobbyView::Show(const bool visible) {
        if (visible_ == visible) return;
        visible_ = visible;
        if (visible) {
            LoadProfilePreferences();
            ShowWindow(viewport_, SW_SHOW);
            Tick();
            SetTimer(panel_, kClockTimer, 1000, nullptr);
            if (!certificate_body_.empty()) SetCertificationVisible(true);
            else SetFocus(buttons_.at(kOuter + static_cast<unsigned>(vm_.outer_tab())));
        } else {
            SetCertificationVisible(false);
            KillTimer(panel_, kClockTimer);
            KillTimer(panel_, kMoveTimer);
            ClearRules();
            vm_.ResetTransientState();
            ShowWindow(viewport_, SW_HIDE);
        }
    }

    bool OfflineLobbyView::HandleKey(const UINT key) {
        if (visible_ && IsWindowVisible(certificate_)) {
            if (key == VK_RETURN || key == VK_SPACE) ConfirmCertification();
            return true;
        }
        if (!visible_ || key != VK_ESCAPE || !vm_.lobby().reservations() || !IsChild(panel_, GetFocus())) return false;
        Command(kCancel);
        return true;
    }

    void OfflineLobbyView::SetServiceSnapshot(const LobbySnapshot &snapshot) {
        platform_json_ = snapshot.native_service && !snapshot.official;
        if (certificate_receipt_ != snapshot.certification_receipt) {
            SetCertificationVisible(false);
            certificate_receipt_ = snapshot.certification_receipt;
            certificate_body_ = Utf8ToWide(snapshot.certification);
            if (visible_ && !certificate_body_.empty()) SetCertificationVisible(true);
        }
        if (!snapshot.origin_lobby) return;
        const bool moved = vm_.SyncServiceSnapshot(snapshot);
        service_clock_ = snapshot.origin_clock;
        service_clock_at_ = snapshot.origin_clock_at;
        if (moved) RoomChanged();
        else if (visible_) Tick();
    }

    void OfflineLobbyView::Refresh() {
        const auto &state = vm_.lobby();
        const auto &timing = vm_.timing();
        const unsigned outer = static_cast<unsigned>(vm_.outer_tab());
        const HWND old_focus = GetFocus();
        const bool pending = vm_.IsPending();
        const bool busy = vm_.IsBusy();
        const auto control = [&](const unsigned id, const bool show, const bool enable) {
            const HWND button = buttons_.at(id);
            if ((IsWindowEnabled(button) != FALSE) != enable) EnableWindow(button, enable);
            if (((GetWindowLongPtrW(button, GWL_STYLE) & WS_VISIBLE) != 0) != show)
                ShowWindow(button, show ? SW_SHOWNA : SW_HIDE);
        };
        for (unsigned i = 0; i < std::size(kTabs); ++i) {
            const bool show = (i != 1 || state.ranked()) && (i != 5 || (state.ranked() && toutenkou_));
            control(kOuter + i, show, true);
        }
        for (unsigned i = 0; i < std::size(kTiers); ++i) control(kTier + i, state.ranked() && outer == 0, true);
        for (unsigned i = 0; i < kRankedSlots; ++i) {
            const auto slot = state.Candidate(vm_.tier(), i);
            const bool normal = outer == 0 && slot.visible;
            const bool parlor = outer == 1 && i < kParlorSlots;
            const bool toutenkou = outer == 5 && i == 0;
            control(kQueue + i, normal || parlor || toutenkou,
                    (normal && !pending && !slot.reserved) || (vm_.official() && toutenkou));
            if (timing.hovered() == static_cast<int>(i) && (!normal || pending || slot.reserved)) Hover(-1);
        }
        const auto contest_action = state.ContestAction(seconds_);
        const bool contest_page = state.contest() && outer == 0;
        control(kContestRegister, contest_page && contest_action == ContestStatus::Register, !pending);
        control(kContestReserve, contest_page && (contest_action == ContestStatus::Open ||
                contest_action == ContestStatus::Reserved), !pending && contest_action == ContestStatus::Open);
        control(kMenu, true, !busy);
        control(kPractice, true, !busy);
        control(kCancel, true, state.reservations() != 0 && !pending);
        control(kLifetime, timing.rule_slot() < 0, true);
        control(kMonthly, timing.rule_slot() < 0, true);
        control(kProfileExport, timing.rule_slot() < 0, true);
        if (IsChild(panel_, old_focus) && (!IsWindowVisible(old_focus) || !IsWindowEnabled(old_focus))) {
            const auto preferred = contest_page && contest_action == ContestStatus::Open && !pending ? kContestReserve :
                state.reservations() && !pending ? kCancel : kOuter + outer;
            SetFocus(buttons_.at(preferred));
        }
        RedrawWindow(panel_, nullptr, nullptr, RDW_INVALIDATE | RDW_ALLCHILDREN);
    }

    void OfflineLobbyView::RequestMove(const std::string &room) {
        const auto cmd = vm_.RequestMove(room, MonotonicMs());
        if (cmd && submit_) { submit_(cmd->kind, cmd->argument); return; }
        if (!vm_.lobby().pending()) return;
        ClearRules();
        SetTimer(panel_, kMoveTimer, OfflineLobbyTiming::kMoveDelay, nullptr);
        Refresh();
    }

    void OfflineLobbyView::CompleteMove() {
        auto &state = vm_.lobby();
        const auto now = MonotonicMs();
        if (!state.pending() || !vm_.timing().MoveReady(now)) return;
        KillTimer(panel_, kMoveTimer);
        const auto room = *state.pending();
        if (room.front() == 'C') {
            const auto event = std::find(std::begin(kEventLobbies), std::end(kEventLobbies), room);
            if (event == std::end(kEventLobbies)) {
                vm_.DeclineOfflineMove();
                Refresh();
                return;
            }
            const auto index = static_cast<unsigned>(event - std::begin(kEventLobbies));
            if (!state.Contest(room)) {
                auto contest = FixtureContest(index, now / 1000);
                contest.title = std::string(kTextLabels[static_cast<std::size_t>(kEvents[index])].label);
                state.SetContest(room, std::move(contest));
            }
        }
        if (!vm_.CompleteOfflineMove(now)) return;
        RoomChanged();
    }

    void OfflineLobbyView::RoomChanged() {
        const auto &state = vm_.lobby();
        const auto &room = state.room();
        ClearRules();
        history_.erase(std::remove(history_.begin(), history_.end(), room), history_.end());
        if (!state.ranked() && !state.contest() && room != kBroadcastLobby) history_.insert(history_.begin(), room);
        if (history_.size() > 8) history_.pop_back();
        vm_.SelectOuterTab(0);
        vm_.SelectTier(RankedTier::General);
        SetWindowTextW(buttons_.at(kOuter), Text(state.ranked() ? Label::lobby_ranked : Label::lobby_match));
        int x = 30;
        for (unsigned i = 0; i < std::size(kTabs); ++i) {
            if (!state.ranked() && i == 1) continue;
            SetWindowPos(buttons_.at(kOuter + i), nullptr, x, 98, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
            x += kTabWidths[i];
        }
        log_(std::string(submit_ ? "SERVICE LOBBY confirmed " : "OFFLINE LOBBY confirmed ") + room);
        action_(Action::RoomConfirmed);
        if (visible_) Tick();
    }

    void OfflineLobbyView::Tick() {
        if (submit_) seconds_ = service_clock_at_ ? service_clock_ + (MonotonicMs() - service_clock_at_) / 1000 : 0;
        else {
            seconds_ = MonotonicMs() / 1000;
            auto &state = vm_.lobby();
            state.SetCounts(state.room(), FixtureCounts(state.room(), seconds_));
        }
        Refresh();
    }

    void OfflineLobbyView::Hover(const int slot) {
        if (vm_.timing().hovered() == slot) return;
        KillTimer(panel_, kRulesTimer);
        switch (vm_.timing().Hover(slot, MonotonicMs())) {
            case OfflineLobbyTiming::HoverEffect::Schedule:
                SetTimer(panel_, kRulesTimer, OfflineLobbyTiming::kRulesDelay, nullptr);
                break;
            case OfflineLobbyTiming::HoverEffect::Redraw:
                InvalidateRect(panel_, nullptr, FALSE);
                break;
            case OfflineLobbyTiming::HoverEffect::None:
                break;
        }
    }

    void OfflineLobbyView::ClearRules() {
        KillTimer(panel_, kRulesTimer);
        vm_.timing().ClearRules();
    }

    void OfflineLobbyView::Command(const unsigned id) {
        const auto found = buttons_.find(id);
        if (found == buttons_.end() || !IsWindowEnabled(found->second) || !IsWindowVisible(found->second)) return;
        if (id >= kOuter && id < kOuter + std::size(kTabs)) {
            ClearRules();
            vm_.SelectOuterTab(static_cast<int>(id - kOuter));
        } else if (id >= kTier && id < kTier + std::size(kTiers)) {
            ClearRules();
            const auto selected_tier = static_cast<RankedTier>(id - kTier);
            vm_.SelectTier(selected_tier);
            SetMonthlyProfile(RankedMonthlyProfile(vm_.monthly_profile(), selected_tier));
        } else if (id >= kQueue && id < kQueue + kRankedSlots) {
            if (vm_.outer_tab() == 0) {
                const unsigned slot = id - kQueue;
                const auto before = vm_.lobby().reservations();
                const auto type = vm_.lobby().Candidate(vm_.tier(), slot).type;
                const auto cmd = vm_.ToggleReservation(slot);
                if (cmd && submit_) submit_(cmd->kind, cmd->argument);
                else if (!submit_ && vm_.lobby().reservations() > before)
                    log_("OFFLINE LOBBY reserved type=" + std::to_string(type));
            }
        } else {
            const auto now = MonotonicMs() / 1000;
            switch (id) {
                case kMenu: ShowMenu(); break;
                case kPractice: ShowPractice(); break;
                case kCancel:
                    if (const auto cmd = vm_.CancelAllReservations(); cmd && submit_)
                        submit_(cmd->kind, cmd->argument);
                    break;
                case kContestRegister: {
                    const auto before = vm_.lobby().ContestAction(now);
                    const auto cmd = vm_.ContestPrimaryAction(now);
                    if (cmd && submit_) submit_(cmd->kind, cmd->argument);
                    else if (!submit_ && vm_.lobby().ContestAction(now) != before)
                        log_("OFFLINE LOBBY fixture registration");
                    break;
                }
                case kContestReserve: {
                    const auto before = vm_.lobby().reservations();
                    const auto cmd = vm_.ContestPrimaryAction(now);
                    if (cmd && submit_) submit_(cmd->kind, cmd->argument);
                    else if (!submit_ && vm_.lobby().reservations() > before)
                        log_("OFFLINE LOBBY fixture contest reservation");
                    break;
                }
                case kLifetime: ChooseProfile(false); break;
                case kMonthly: ChooseProfile(true); break;
                case kProfileExport: ShowProfileExportMenu(); break;
            }
        }
        Tick();
    }

    void OfflineLobbyView::ShowMenu() {
        const auto &state = vm_.lobby();
        constexpr UINT ranked = 101, event = 102, broadcast = 105, number = 106, replay = 107,
            minimize = 108, settings = 109, logout = 110, practice_rooms = 111;
        const auto menu = CreatePopupMenu(), rooms = CreatePopupMenu(), display = CreatePopupMenu();
        MenuItem(rooms, ranked, Label::lobby_title, state.ranked() ? MF_CHECKED : 0);
        for (unsigned i = 0; i < std::size(kEvents); ++i)
            MenuItem(rooms, event + i, kEvents[i], state.room() == kEventLobbies[i] ? MF_CHECKED : 0);
        MenuItem(rooms, broadcast, Label::lobby_broadcast, state.room() == kBroadcastLobby ? MF_CHECKED : 0);
        if (!history_.empty()) AppendMenuW(rooms, MF_SEPARATOR, 0, nullptr);
        // Keep menu commands bound to the list the popup actually displayed.
        const auto history = history_;
        for (unsigned i = 0; i < history.size(); ++i)
            AppendMenuW(rooms, MF_STRING | (state.room() == history[i] ? MF_CHECKED : 0),
                        kHistory + i, Utf8ToWide(history[i]).c_str());
        AppendMenuW(rooms, MF_SEPARATOR, 0, nullptr);
        MenuItem(rooms, 0, Label::lobby_edit_history, MF_GRAYED);
        MenuItem(rooms, number, Label::lobby_enter_number);
        AppendMenuW(menu, MF_POPUP, reinterpret_cast<UINT_PTR>(rooms), Text(Label::lobby_move));
        if (platform_json_)
            AppendMenuW(menu, vm_.IsBusy() ? MF_GRAYED : MF_STRING, practice_rooms, L"练习与好友房");
        AppendMenuW(menu, MF_SEPARATOR, 0, nullptr);
        MenuItem(menu, 0, Label::lobby_analysis_script, MF_GRAYED);
        MenuItem(menu, 0, Label::lobby_open_url, MF_GRAYED);
        MenuItem(menu, replay, Label::lobby_open_replay);
        AppendMenuW(menu, MF_SEPARATOR, 0, nullptr);
        MenuItem(display, 0, Label::lobby_fullscreen, MF_GRAYED);
        MenuItem(display, minimize, Label::lobby_minimize);
        AppendMenuW(menu, MF_POPUP, reinterpret_cast<UINT_PTR>(display), Text(Label::lobby_display));
        MenuItem(menu, settings, Label::lobby_settings);
        AppendMenuW(menu, MF_SEPARATOR, 0, nullptr);
        MenuItem(menu, 0, Label::lobby_payment, MF_GRAYED);
        AppendMenuW(menu, MF_SEPARATOR, 0, nullptr);
        MenuItem(menu, logout, Label::lobby_logout);
        const UINT pick = Popup(menu, buttons_.at(kMenu), panel_);
        if (pick == ranked) RequestMove(kRankedLobby);
        else if (pick == practice_rooms) action_(Action::PracticeAndFriendRooms);
        else if (pick >= event && pick < event + kEventLobbies.size()) RequestMove(kEventLobbies[pick - event]);
        else if (pick == broadcast) RequestMove(kBroadcastLobby);
        else if (pick >= kHistory && pick - kHistory < history.size()) RequestMove(history[pick - kHistory]);
        else if (pick == number) {
            const auto room = RoomNumberDialog::Show(parent_);
            if (!room.empty()) RequestMove(room);
        } else if (pick == replay) action_(Action::OpenReplay);
        else if (pick == minimize) ShowWindow(GetAncestor(parent_, GA_ROOT), SW_MINIMIZE);
        else if (pick == settings) action_(Action::Settings);
        else if (pick == logout) action_(Action::Logout);
    }

    void OfflineLobbyView::ShowPractice() const
    {
        if (platform_json_) {
            if (!vm_.IsBusy()) action_(Action::PracticeAndFriendRooms);
            return;
        }
        const auto menu = CreatePopupMenu();
        for (auto label: {Label::lobby_practice_riichi_fast, Label::lobby_practice_riichi, Label::lobby_practice_riichi_three})
            MenuItem(menu, 0, label, MF_GRAYED);
        AppendMenuW(menu, MF_SEPARATOR, 0, nullptr);
        const UINT parlor_state = vm_.official() && submit_ && vm_.lobby().ranked() ? MF_ENABLED : MF_GRAYED;
        MenuItem(menu, 1024, Label::lobby_practice_parlor_0, parlor_state);
        MenuItem(menu, 0, Label::lobby_practice_parlor_2, MF_GRAYED);
        MenuItem(menu, 1552, Label::lobby_practice_parlor_three, parlor_state);
        AppendMenuW(menu, MF_SEPARATOR, 0, nullptr);
        MenuItem(menu, 1, Label::lobby_practice_toutenkou, vm_.official() ? MF_ENABLED : MF_GRAYED);
        const UINT pick = Popup(menu, buttons_.at(kPractice), panel_);
        if (pick) log_("SERVICE LOBBY practice pick=" + std::to_string(pick) +
                       " ready=" + std::to_string(vm_.service_ready()));
        if ((pick == 1024 || pick == 1552) && vm_.official() && submit_)
            submit_("join", std::to_string(pick));
    }

    void OfflineLobbyView::ShowProfileExportMenu() {
        constexpr UINT kCopyText = 0xFC2, kSaveImage = 0xFC3;
        const auto menu = CreatePopupMenu();
        MenuItem(menu, kCopyText, Label::lobby_profile_copy_text);
        MenuItem(menu, kSaveImage, Label::lobby_profile_save_image);
        const UINT pick = Popup(menu, buttons_.at(kProfileExport), panel_);
        if (pick == kCopyText) CopyProfileText();
        else if (pick == kSaveImage) SaveProfileImage();
    }

    void OfflineLobbyView::CopyProfileText() const
    {
        SYSTEMTIME now{};
        GetLocalTime(&now);
        char timestamp[64]{};
        std::snprintf(timestamp, std::size(timestamp), "%04u/%02u/%02u %02u:%02u:%02u",
                      now.wYear, now.wMonth, now.wDay, now.wHour, now.wMinute, now.wSecond);
        const auto text = Utf8ToWide(FormatProfileClipboardText(
            vm_.lobby().profile, platform_json_ ? std::array<LobbyStatistics, 2>{} : private_lifetime_,
            vm_.lifetime_profile(), vm_.monthly_profile(), vm_.official(), timestamp));
        if (!OpenClipboard(panel_)) return;
        EmptyClipboard();
        const std::size_t bytes = (text.size() + 1) * sizeof(wchar_t);
        if (const HGLOBAL mem = GlobalAlloc(GMEM_MOVEABLE, bytes)) {
            if (auto *dest = static_cast<wchar_t *>(GlobalLock(mem))) {
                std::memcpy(dest, text.c_str(), bytes);
                GlobalUnlock(mem);
                if (!SetClipboardData(CF_UNICODETEXT, mem)) GlobalFree(mem);
            } else GlobalFree(mem);
        }
        CloseClipboard();
    }

    void OfflineLobbyView::SaveProfileImage() {
        SYSTEMTIME now{};
        GetLocalTime(&now);
        wchar_t path[MAX_PATH]{};
        std::swprintf(path, std::size(path), L"tenhou_prof_%04u%02u%02u.png", now.wYear, now.wMonth, now.wDay);
        OPENFILENAMEW dialog{};
        dialog.lStructSize = sizeof(dialog);
        dialog.hwndOwner = parent_;
        dialog.lpstrFilter = L"PNG 图像 (*.png)\0*.png\0所有文件 (*.*)\0*.*\0\0";
        dialog.lpstrFile = path;
        dialog.nMaxFile = static_cast<DWORD>(std::size(path));
        dialog.lpstrDefExt = L"png";
        dialog.lpstrTitle = Text(Label::lobby_profile_save_image);
        dialog.Flags = OFN_OVERWRITEPROMPT | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR;
        if (!GetSaveFileNameW(&dialog)) return;

        CLSID png{};
        if (!FindPngEncoder(png)) return;
        constexpr int kProfX = 320, kProfY = 30, kProfW = 240, kProfH = 370;
        Gdiplus::Bitmap image(kProfW, kProfH, PixelFormat32bppRGB);
        {
            Gdiplus::Graphics graphics(&image);
            HDC dc = graphics.GetHDC();
            const int saved = SaveDC(dc);
            const RECT full{0, 0, kProfW, kProfH};
            FillRect(dc, &full, static_cast<HBRUSH>(GetStockObject(WHITE_BRUSH)));
            OffsetViewportOrgEx(dc, -kProfX, -kProfY, nullptr);
            SetBkMode(dc, TRANSPARENT);
            SelectObject(dc, font_);
            PaintProfile(dc);
            for (unsigned id : {kLifetime, kMonthly}) {
                const HWND button = buttons_.at(id);
                if (!IsWindowVisible(button)) continue;
                RECT rect{};
                GetWindowRect(button, &rect);
                MapWindowPoints(nullptr, panel_, reinterpret_cast<POINT *>(&rect), 2);
                PaintButton({ODT_BUTTON, id, 0, ODA_DRAWENTIRE, 0, button, dc, rect, 0});
            }
            RestoreDC(dc, saved);
            graphics.ReleaseHDC(dc);
        }
        image.Save(path, &png, nullptr);
    }

    void OfflineLobbyView::ChooseProfile(const bool monthly) {
        const unsigned lifetime = vm_.lifetime_profile();
        const unsigned current_monthly = vm_.monthly_profile();
        constexpr UINT help = 3000;
        const auto menu = CreatePopupMenu();
        const auto append = [&](const HMENU target, const unsigned type, const std::string_view label) {
            const bool selected = type == (monthly ? current_monthly : lifetime);
            AppendMenuW(target, MF_STRING | (selected ? MF_CHECKED : 0), type, Utf8ToWide(label).c_str());
        };
        const auto separator = [](const HMENU target) { AppendMenuW(target, MF_SEPARATOR, 0, nullptr); };
        const auto submenu = [&](HMENU child, const std::wstring &label, const bool selected) {
            AppendMenuW(menu, MF_POPUP | (selected ? MF_CHECKED : 0),
                        reinterpret_cast<UINT_PTR>(child), label.c_str());
        };
        const auto amber = CreatePopupMenu();
        if (monthly) {
            for (unsigned tier = 0; tier < std::size(kTiers); ++tier) {
                const auto ranked = CreatePopupMenu();
                const auto ranked_tier = static_cast<RankedTier>(tier);
                for (unsigned i = 0; i < kRankedMonthlyProfiles.size(); ++i) {
                    if (i == 3 || i == 6) separator(ranked);
                    const auto type = RankedMonthlyProfile(kRankedMonthlyProfiles[i], ranked_tier);
                    append(ranked, type, RankedMonthlyLabel(type));
                }
                submenu(ranked, std::wstring(Text(Label::lobby_ranked)) + L" " + Text(kTiers[tier]),
                        RankedMonthlyProfile(current_monthly, ranked_tier) == current_monthly);
            }
            separator(menu);
            for (unsigned i = 0; i < kAmberMonthlyProfiles.size(); ++i) {
                if (i == 3 || i == 6) separator(amber);
                append(amber, kAmberMonthlyProfiles[i], AmberProfileLabel(i));
            }
            submenu(amber, Text(Label::lobby_amber), (current_monthly & 0x600) != 0);
            separator(menu);
            MenuItem(menu, help, Label::lobby_public_rankings);
        } else {
            append(menu, kRankedFourProfile, LifetimeProfileLabel(kRankedFourProfile));
            append(menu, kRankedThreeProfile, LifetimeProfileLabel(kRankedThreeProfile));
            separator(menu);
            append(amber, kAmberRatingProfile, LifetimeProfileLabel(kAmberRatingProfile));
            append(amber, kAmberGProfile, LifetimeProfileLabel(kAmberGProfile));
            for (unsigned i = 0; i < kAmberLifetimeProfiles.size(); ++i) {
                if (i == 0 || i == 3 || i == 6) separator(amber);
                append(amber, kAmberLifetimeProfiles[i], AmberProfileLabel(i));
            }
            submenu(amber, Text(Label::lobby_amber), lifetime >= 600);
            separator(menu);
            append(menu, kPrivateFourProfile, LifetimeProfileLabel(kPrivateFourProfile));
            append(menu, kPrivateThreeProfile, LifetimeProfileLabel(kPrivateThreeProfile));
            separator(menu);
            MenuItem(menu, help, Label::lobby_private_reset);
        }

        const auto button = buttons_.at(monthly ? kMonthly : kLifetime);
        const auto choice = Popup(menu, button, panel_);
        if (choice == help) {
            if (monthly) {
                ShellExecuteW(panel_, L"open", L"https://tenhou.net/ranking.html", nullptr, nullptr, SW_SHOWNORMAL);
            } else if (MessageBoxW(panel_, Text(Label::lobby_private_reset_prompt), Text(Label::lobby_private_reset),
                                   MB_YESNO | MB_ICONQUESTION | MB_DEFBUTTON2) == IDYES) {
                for (unsigned i = 0; i < private_lifetime_.size(); ++i) {
                    WritePreference(config_, "STATUS", kPrivateProfileKeys[i], nullptr);
                    private_lifetime_[i] = {};
                }
            }
        } else if (monthly && ValidMonthlyProfile(choice)) {
            SetMonthlyProfile(choice);
        } else if (!monthly && choice) {
            vm_.SetLifetimeProfile(choice);
            SetWindowTextW(button, Utf8ToWide(LifetimeProfileCaption(choice)).c_str());
            WritePreferenceInt(config_, "REBUILD", "ProfileLifetime", static_cast<int>(choice));
        }
    }

    void OfflineLobbyView::LoadProfilePreferences() {
        const auto saved_lifetime = static_cast<unsigned>(
            PreferenceInt(config_, "REBUILD", "ProfileLifetime", static_cast<int>(vm_.lifetime_profile())));
        if (!LifetimeProfileLabel(saved_lifetime).empty()) vm_.SetLifetimeProfile(saved_lifetime);
        const auto saved_monthly = static_cast<unsigned>(
            PreferenceInt(config_, "REBUILD", "ProfileMonthly", static_cast<int>(vm_.monthly_profile())));
        vm_.SetMonthlyProfile(saved_monthly);
        SetWindowTextW(buttons_.at(kLifetime), Utf8ToWide(LifetimeProfileCaption(vm_.lifetime_profile())).c_str());
        SetWindowTextW(buttons_.at(kMonthly), Utf8ToWide(MonthlyProfileCaption(vm_.monthly_profile())).c_str());
        for (unsigned i = 0; i < private_lifetime_.size(); ++i)
            private_lifetime_[i] = ReadPrivateLobbyStatistics(PreferenceString(config_, "STATUS", kPrivateProfileKeys[i]));
    }

    void OfflineLobbyView::SetMonthlyProfile(const unsigned type) {
        if (vm_.SetMonthlyProfile(type)) {
            SetWindowTextW(buttons_.at(kMonthly), Utf8ToWide(MonthlyProfileCaption(type)).c_str());
            WritePreferenceInt(config_, "REBUILD", "ProfileMonthly", static_cast<int>(type));
        }
        if (vm_.official() && submit_) submit_("monthly-profile", std::to_string(type));
    }

    void OfflineLobbyView::SetCertificationVisible(const bool show) {
        KillTimer(certificate_, kCertificateTimer);
        if (vm_.timing().certificate_closing()) {
            certificate_body_.clear();
        }
        vm_.timing().ResetCertificate(MonotonicMs());
        ShowWindow(certificate_ok_, SW_HIDE);
        EnableWindow(panel_, !show);
        ShowWindow(certificate_, show ? SW_SHOW : SW_HIDE);
        if (!show) return;
        SetFocus(certificate_);
        SetTimer(certificate_, kCertificateTimer, OfflineLobbyTiming::kCertificateTick, nullptr);
        InvalidateRect(certificate_, nullptr, FALSE);
    }

    void OfflineLobbyView::ConfirmCertification() {
        if (!IsWindowVisible(certificate_ok_) || !vm_.timing().CloseCertificate(MonotonicMs())) return;
        ShowWindow(certificate_ok_, SW_HIDE);
        SetTimer(certificate_, kCertificateTimer, OfflineLobbyTiming::kCertificateTick, nullptr);
    }

    void OfflineLobbyView::PaintCertification(HDC dc) {
        POINT origin{};
        MapWindowPoints(certificate_, viewport_, &origin, 1);
        const int saved = SaveDC(dc);
        OffsetViewportOrgEx(dc, -origin.x, -origin.y, nullptr);
        PaintLobby(dc);
        RestoreDC(dc, saved);

        const int w = certificate_width_, h = certificate_height_;
        const auto [zoom, alpha] = vm_.timing().CertificateFrame(MonotonicMs());
        const float scale = certificate_scale_;
        RECT button{};
        GetClientRect(certificate_ok_, &button);
        POINT pos{};
        MapWindowPoints(certificate_ok_, certificate_, &pos, 1);

        certificate_surface_.PaintDc(dc, {0, 0, w, h}, [&](ID2D1RenderTarget &rt, const int cw, const int ch) {
            const float cx = cw * 0.5f, cy = ch * 0.5f;
            rt.SetTransform(D2D1::Matrix3x2F::Scale(zoom, zoom, D2D1::Point2F(cx, cy)));
            const auto with_alpha = [&](const std::uint32_t argb) {
                auto c = d2d::Argb(argb);
                c.a *= alpha;
                return c;
            };
            d2d::FillRect(rt, d2d::RectF(0.0f, 0.0f, static_cast<float>(cw), static_cast<float>(ch)),
                          with_alpha(0xdd000000u));
            const float right = static_cast<float>(cw) - 0.5f;
            const float bottom = static_cast<float>(ch) - 0.5f;
            d2d::DrawLine(rt, {0.5f, 0.5f}, {right, 0.5f}, with_alpha(0xffccccccu));
            d2d::DrawLine(rt, {0.5f, 0.5f}, {0.5f, bottom}, with_alpha(0xffaaaaaau));
            d2d::DrawLine(rt, {right, 0.5f}, {right, bottom}, with_alpha(0xff888888u));
            d2d::DrawLine(rt, {0.5f, bottom}, {right, bottom}, with_alpha(0xff666666u));

            // DisplayArtwork holds the HD lobby pack even with the SD canvas.
            auto title = artwork_.TextRun(TextKey::title_certification, 580 * 0.5f * 1.4f, 75 * 1.4f, true);
            TextRenderContext context;
            context.native_layout_scale = scale / 1.4;
            d2d::DrawTextRun(rt, artwork_.Text(), context, title, alpha);

            const float margin = 10.0f * scale;
            const auto body_rect = d2d::RectF(margin, 180.0f * scale,
                                              static_cast<float>(cw) - 2.0f * margin,
                                              (470.0f - 180.0f - 60.0f) * scale);
            d2d::DrawTextString(rt, certificate_body_, body_rect, scale * (44.0f / 3.0f), L"System",
                          with_alpha(0xffffffffu), 1, 0, true, false, true);

            // Simulated child OK button included in the entrance/exit fade.
            if (button.right > 0 && button.bottom > 0) {
                const auto btn_rect = d2d::RectF(static_cast<float>(pos.x), static_cast<float>(pos.y),
                                                 static_cast<float>(button.right), static_cast<float>(button.bottom));
                d2d::FillVerticalGradient(rt, btn_rect, with_alpha(0xffffffffu), with_alpha(0xffdddddd));
                d2d::DrawRect(rt, btn_rect, with_alpha(0xff888888u), 1.0f);
                d2d::DrawTextString(rt, L"确定", btn_rect, 12.0f * scale, L"MS UI Gothic",
                              with_alpha(0xff222222u), 1, 1, false, false, true);
            }
        });
    }

    void OfflineLobbyView::PaintViewportD2D(ID2D1RenderTarget &rt, const int width, const int height) {
        rt.Clear(d2d::Rgba(0, 0, 0));
        if (background_.bgra.empty() || width <= 0 || height <= 0) return;
        d2d::DrawImage(rt, background_, d2d::RectF(0.0f, 0.0f, static_cast<float>(width),
                                                   static_cast<float>(height)));
    }

    void OfflineLobbyView::PaintViewport(const HDC dc) {
        RECT client{};
        GetClientRect(viewport_, &client);
        viewport_surface_.PaintDc(dc, client, [&](ID2D1RenderTarget &rt, const int w, const int h) {
            PaintViewportD2D(rt, w, h);
        });
    }

    void OfflineLobbyView::Capture(HDC dc) {
        if (!IsWindowVisible(viewport_)) return;
        PaintLobby(dc);
        if (!IsWindowVisible(certificate_)) return;
        POINT origin{};
        MapWindowPoints(certificate_, viewport_, &origin, 1);
        const int saved = SaveDC(dc);
        OffsetViewportOrgEx(dc, -origin.x, -origin.y, nullptr);
        PaintCertification(dc);
        if (IsWindowVisible(certificate_ok_)) {
            POINT button{};
            MapWindowPoints(certificate_ok_, certificate_, &button, 1);
            OffsetViewportOrgEx(dc, button.x, button.y, nullptr);
            SendMessageW(certificate_ok_, WM_PRINTCLIENT, reinterpret_cast<WPARAM>(dc), PRF_CLIENT);
        }
        RestoreDC(dc, saved);
    }

    void OfflineLobbyView::PaintLobby(const HDC dc) {
        PaintViewport(dc);
        RECT bounds{};
        GetWindowRect(panel_, &bounds);
        MapWindowPoints(nullptr, viewport_, reinterpret_cast<POINT *>(&bounds), 2);
        const int saved = SaveDC(dc);
        OffsetViewportOrgEx(dc, bounds.left, bounds.top, nullptr);
        PaintPanel(dc);
        for (const auto &[id, button] : buttons_) {
            if (!IsWindowVisible(button)) continue;
            RECT rect{};
            GetWindowRect(button, &rect);
            MapWindowPoints(nullptr, panel_, reinterpret_cast<POINT *>(&rect), 2);
            const UINT state = (IsWindowEnabled(button) ? 0 : ODS_DISABLED) | (button == GetFocus() ? ODS_FOCUS : 0);
            PaintButton({ODT_BUTTON, id, 0, ODA_DRAWENTIRE, state, button, dc, rect, 0});
        }
        RestoreDC(dc, saved);
    }

    void OfflineLobbyView::PaintPanel(const HDC dc) {
        const auto &state = vm_.lobby();
        const unsigned outer = static_cast<unsigned>(vm_.outer_tab());
        panel_surface_.PaintDc(dc, {0, 0, kPanelWidth, kPanelHeight}, [&](ID2D1RenderTarget &rt, const int w, const int h) {
            rt.Clear(d2d::Rgba(255, 255, 255));
            const auto &frame = artwork_.Get(592);
            if (!frame.bgra.empty()) {
                d2d::DrawImage(rt, frame, d2d::RectF(0.0f, 0.0f, static_cast<float>(w), static_cast<float>(h)));
            }
        });
        SetBkMode(dc, TRANSPARENT);
        SelectObject(dc, font_);
        std::wstring title = Text(Label::lobby_title);
        if (state.contest()) title = state.Contest() ? Utf8ToWide(state.Contest()->title) : Text(Label::lobby_contest);
        else if (state.room() == kBroadcastLobby) title = Text(Label::lobby_broadcast);
        else if (!state.ranked()) title = Text(Label::lobby_private_room);
        title += L"  " + Utf8ToWide(state.room());
        Draw(dc, title, {30, 44, 320, 64}, DT_CENTER);
        Line(dc, {50, 67, 300, 68});
        Line(dc, {320, 30, 321, 400});
        Line(dc, {30, 119, 320, 120});
        Line(dc, {30, 349, 320, 350});
        std::wstring status = vm_.official() ? L"天凤官方" : Text(submit_ ? Label::lobby_service : Label::lobby_offline);
        if (state.pending()) status = std::wstring(Text(Label::lobby_switching)) + L"  " + Utf8ToWide(*state.pending());
        else if (!vm_.service_pending().empty()) status = Text(Label::lobby_waiting_receipt);
        else if (!vm_.service_error().empty()) status = Utf8ToWide(vm_.ServiceErrorSummary());
        else if (vm_.move_declined()) status = Text(Label::lobby_unknown_contest);
        else if (!state.contest()) {
            const auto &n = state.counts().totals;
            status += L"  " + std::wstring(Text(Label::lobby_connected)) + L" " + std::to_wstring(n[0]);
            status += L"  " + std::wstring(Text(Label::lobby_waiting)) + L" " + std::to_wstring(n[2]);
            if (!submit_) status += L"  " + std::wstring(Text(Label::lobby_final_round)) + L" " + std::to_wstring(n[3]);
        }
        Draw(dc, status, {30, 72, 320, 94}, DT_CENTER, kAccent);
        if (outer <= 1 || outer == 5) {
            if (state.contest()) PaintContest(dc);
            else PaintCandidates(dc);
        } else {
            RECT detail{50, 146, 300, 306};
            const auto text = Text(outer == 4 ? Label::lobby_offline_help :
                submit_ ? Label::lobby_service_entry : Label::lobby_entry_only);
            SetTextColor(dc, kMuted);
            DrawTextW(dc, text, -1, &detail, DT_WORDBREAK | DT_NOPREFIX);
        }
        if (state.reservations()) {
            const auto count = Text(Label::lobby_reserved_count) + (L" " + std::to_wstring(state.reservations()));
            Draw(dc, count, {254, 365, 319, 385}, DT_RIGHT, kAccent);
        }
        if (vm_.timing().rule_slot() < 0) PaintProfile(dc);
        else PaintRules(dc);
    }

    void OfflineLobbyView::PaintCandidates(const HDC dc) {
        const auto &state = vm_.lobby();
        const unsigned outer = static_cast<unsigned>(vm_.outer_tab());
        const auto tier = vm_.tier();
        if (outer == 0) {
            const bool guest = state.ranked() && !state.profile.ranked_allowed;
            const auto requirement = guest ? Label::lobby_service_account :
                state.ranked() ? kRequirements[static_cast<unsigned>(tier)] : Label::lobby_all_players;
            Draw(dc, Text(requirement), {state.ranked() && !guest ? 187L : 50L, 124, 311, 145}, DT_RIGHT, kMuted);
            Line(dc, {40, 145, 310, 146});
        }
        if (outer != 5) {
            Draw(dc, Text(Label::lobby_east), {125, 149, 175, 168}, DT_CENTER);
            Draw(dc, Text(Label::lobby_south), {215, 149, 265, 168}, DT_CENTER);
        }
        const unsigned slots = outer == 0 ? kRankedSlots : outer == 1 ? kParlorSlots : 1u;
        for (unsigned i = 0; i < slots; ++i) {
            const auto bounds = QueueBounds(i);
            const auto candidate = state.Candidate(tier, i);
            const auto label = outer == 0 ? kRows[i / 2] :
                               outer == 1 ? kParlorRows[i / 2] : Label::lobby_three_six_red;
            if (!(i % 2)) Draw(dc, Text(label), {49, bounds.top, 126, bounds.bottom});
            const auto index = outer == 0 ? candidate.count_slot : outer == 1 ? 96 + i : 112;
            const auto &counts = state.counts();
            const auto number = std::to_wstring(counts.waiting[index]) + L":" + std::to_wstring(counts.playing[index]);
            Draw(dc, number, {bounds.right + 4, bounds.top, bounds.right + 47, bounds.bottom}, DT_LEFT,
                 outer == 0 && candidate.visible ? kInk : kMuted);
        }
    }

    void OfflineLobbyView::PaintContest(const HDC dc) const
    {
        const auto &state = vm_.lobby();
        const auto *contest = state.Contest();
        if (!contest) {
            Draw(dc, Text(Label::lobby_contest_loading), {50, 158, 308, 180}, DT_CENTER, kMuted);
            return;
        }
        const auto players = contest->players == 3 ? Label::lobby_three_players : Label::lobby_four_players;
        const auto format = (contest->rule & 8) ? Label::lobby_south : Label::lobby_east;
        const auto type = std::wstring(Text(players)) + L" · " + Text(format);
        Draw(dc, type, {50, 155, 306, 176});
        if (contest->fee)
            Draw(dc, Text(Label::lobby_fee) + (L"  " + std::to_wstring(contest->fee)), {50, 183, 306, 203});
        if (contest->premium_only) Draw(dc, Text(Label::lobby_premium), {50, 209, 306, 229});
        Line(dc, {50, 239, 302, 240});
        constexpr Label status[]{Label::lobby_contest_loading, Label::lobby_contest_blocked, Label::lobby_contest_register,
            Label::lobby_contest_unregistered, Label::lobby_contest_before, Label::lobby_contest_open,
            Label::lobby_contest_closed, Label::lobby_contest_reserved};
        const auto action = state.ContestAction(seconds_);
        const auto text = std::wstring(Text(status[static_cast<unsigned>(action)]));
        std::wstring countdown;
        if (action == ContestStatus::BeforeStart) countdown = L"  " + std::to_wstring(contest->start - seconds_) +
            L" " + Text(Label::lobby_seconds);
        Draw(dc, text + countdown, {50, 250, 306, 272}, DT_LEFT, kAccent);
        if (action == ContestStatus::Open) {
            const auto deadline = std::wstring(Text(Label::lobby_contest_window)) + L"  " +
                std::to_wstring(contest->end - seconds_) + L" " + Text(Label::lobby_seconds);
            Draw(dc, deadline, {50, 275, 306, 298}, DT_LEFT, kMuted);
        }
    }

    void OfflineLobbyView::PaintProfile(HDC dc) const
    {
        const auto &profile = vm_.lobby().profile;
        const unsigned lifetime = vm_.lifetime_profile();
        const unsigned monthly = vm_.monthly_profile();
        const bool official = vm_.official();
        SIZE unit{};
        GetTextExtentPoint32W(dc, L"a", 1, &unit);
        const int cy = std::max<int>(12, unit.cy);

        // Exact WC_LOBBY_PROF (0042a8e3..0042aa60): vertical border at x=320, centered 2-line name + expiry.
        ProfileLine(dc, 320, 30, 320, 400);
        const std::wstring header_block = Utf8ToWide(profile.name) + L"\r\n" +
            std::wstring(Text(Label::lobby_membership_expiry)) + L" : " + Utf8ToWide(FormatExpiry(profile.membership_expiry));
        RECT header_rect{335, 30, 555, 60};
        SetTextColor(dc, kProfileInk);
        DrawTextW(dc, header_block.c_str(), static_cast<int>(header_block.size()), &header_rect,
                  DT_CENTER | DT_NOPREFIX);

        const bool ranked = lifetime == kRankedFourProfile || lifetime == kRankedThreeProfile;
        const bool private_room = lifetime == kPrivateFourProfile || lifetime == kPrivateThreeProfile;
        const bool three = lifetime == kRankedThreeProfile || lifetime == kPrivateThreeProfile ||
                           lifetime == kAmberLifetimeProfiles[6] || lifetime == kAmberLifetimeProfiles[7];
        const auto amber_it = std::find(kAmberLifetimeProfiles.begin(), kAmberLifetimeProfiles.end(), lifetime);
        const bool amber_chips = amber_it != kAmberLifetimeProfiles.end() &&
                                 (lifetime % 10 != 1); // *02, *03, *12, *13, *23, *33 have chip bit 0x200.

        const LobbyStatistics empty{};
        const auto extra = profile.other_lifetime.find(lifetime);
        const auto &all = ranked ? profile.lifetime[three] : private_room ? (platform_json_ ? empty : private_lifetime_[three]) :
                          extra != profile.other_lifetime.end() ? extra->second : empty;

        if (lifetime == kAmberRatingProfile || lifetime == kAmberGProfile) {
            // Exact 0042c395..0042c810: 8-row Amber summary table.
            int y = 84;
            for (unsigned i = 0; i < kAmberLifetimeProfiles.size(); ++i) {
                const auto it = profile.other_lifetime.find(kAmberLifetimeProfiles[i]);
                std::wstring value = L"-";
                if (it != profile.other_lifetime.end()) {
                    const auto &stats = it->second;
                    if (lifetime == kAmberRatingProfile && stats.rating)
                        value = L"R" + std::to_wstring(stats.rating);
                    if (lifetime == kAmberGProfile && stats.average_g_hundredths)
                        value = L"G" + Decimal(*stats.average_g_hundredths, 2);
                }
                RECT left_r{335, y, 485, y + cy};
                RECT right_r{485, y, 555, y + cy};
                SetTextColor(dc, kProfileInk);
                const auto label = Utf8ToWide(AmberProfileLabel(i));
                DrawTextW(dc, label.c_str(), static_cast<int>(label.size()), &left_r, DT_LEFT | DT_SINGLELINE | DT_NOPREFIX);
                DrawTextW(dc, value.c_str(), static_cast<int>(value.size()), &right_r, DT_RIGHT | DT_SINGLELINE | DT_NOPREFIX);
                if (i == 2 || i == 5) ProfileLine(dc, 335, y + cy + 1, 555, y + cy + 1);
                y += 13;
            }
        } else {
            // Exact 0042b1ed..0042b3dc: rank/R/G header line + full underline from 335 to 555.
            std::wstring summary = L"-";
            if (ranked) {
                if (profile.ranked_allowed) {
                    const auto &rank = three ? profile.three : profile.four;
                    if (rank.rating > 0 || all.games > 0 || all.points != 0 || rank.code > 0) {
                        const auto target = official && !all.next_points ? std::wstring{} : L"/" + std::to_wstring(all.next_points);
                        summary = Utf8ToWide(RankGradeName(rank.code)) + L" " + std::to_wstring(all.points) + target +
                                  L"pt R" + std::to_wstring(rank.rating);
                    } else {
                        summary = L"新人";
                    }
                }
            } else if (!private_room && (all.rating || all.average_g_hundredths)) {
                summary.clear();
                if (all.rating) summary = L"R" + std::to_wstring(all.rating);
                if (all.average_g_hundredths) {
                    if (!summary.empty()) summary += L"  ";
                    summary += L"G" + Decimal(*all.average_g_hundredths, 2);
                }
            }
            const int summary_y = 85;
            RECT summary_rect{335, summary_y, 555, summary_y + cy};
            SetTextColor(dc, kProfileInk);
            DrawTextW(dc, summary.c_str(), static_cast<int>(summary.size()), &summary_rect, DT_CENTER | DT_NOPREFIX);
            ProfileLine(dc, 335, summary_y + cy, 555, summary_y + cy);

            // Exact 0042c139..0042c2be: 14 lifetime items in 3 columns with 10px gaps.
            // Col 0: x=335 w=57 (335..392), Col 1: x=402 w=81 (402..483), Col 2: x=493 w=62 (493..555).
            const bool have_games = all.games > 0;
            const bool have_game_rates = have_games && (!submit_ || official || private_room);
            const bool have_hand_rates = all.hands > 0 || (!submit_ && have_games);
            const int raw_places_sum = std::accumulate(all.place_counts.begin(), all.place_counts.end(), 0);
            const bool use_raw_places = have_games && raw_places_sum == all.games;
            const auto place_rate = [&](const int idx) {
                return use_raw_places ? static_cast<double>(all.place_counts[idx]) / static_cast<double>(all.games)
                                      : static_cast<double>(all.place_per_mille[idx]) / 1000.0;
            };
            const auto hand_rate = [&](const int raw_count, const int permille) {
                return all.hands > 0 && (raw_count > 0 || all.win_count > 0 || all.deal_in_count > 0 ||
                                         all.call_count > 0 || all.reach_count > 0)
                    ? static_cast<double>(raw_count) / static_cast<double>(all.hands)
                    : static_cast<double>(permille) / 1000.0;
            };
            const double bust_rate = use_raw_places && (all.bust_count > 0 || all.bust_per_mille == 0)
                ? static_cast<double>(all.bust_count) / static_cast<double>(all.games)
                : static_cast<double>(all.bust_per_mille) / 1000.0;
            const double avg_score = use_raw_places && (all.total_score != 0.0 || all.average_score_hundredths == 0)
                ? all.total_score / static_cast<double>(all.games)
                : static_cast<double>(all.average_score_hundredths) / 100.0;
            const double avg_place = use_raw_places
                ? static_cast<double>(all.place_counts[0] + all.place_counts[1] * 2 +
                                      all.place_counts[2] * 3 + all.place_counts[3] * 4) / static_cast<double>(all.games)
                : static_cast<double>(all.average_place_hundredths) / 100.0;

            struct LifetimeRow {
                Label label;
                std::wstring value;
                bool grayed;
            };
            const std::array<LifetimeRow, 14> items{{
                {Label::lobby_place_1, have_games ? Utf8ToWide(FormatRate(place_rate(0), 3)) : L"-", false},
                {Label::lobby_place_2, have_games ? Utf8ToWide(FormatRate(place_rate(1), 3)) : L"-", false},
                {Label::lobby_place_3, have_games ? Utf8ToWide(FormatRate(place_rate(2), 3)) : L"-", false},
                {Label::lobby_place_4, !three && have_games ? Utf8ToWide(FormatRate(place_rate(3), 3)) : L"-", three},
                {Label::lobby_bust, have_game_rates ? Utf8ToWide(FormatRate(bust_rate, 3)) : L"-", false},
                {Label::lobby_games, have_games || (submit_ && !official && ranked) ? std::to_wstring(all.games) : L"-", false},
                {Label::lobby_average_score, have_game_rates ? Utf8ToWide(FormatSignedAdaptive(avg_score, 2)) : L"-", false},
                {Label::lobby_average_place, have_games ? Utf8ToWide(FormatFixedTrunc(avg_place, 2, false, nullptr)) : L"-", false},
                {Label::lobby_average_income, amber_chips && all.average_income ? Utf8ToWide(FormatSignedAdaptive(*all.average_income, 2)) : L"-", !amber_chips},
                {Label::lobby_average_chips, amber_chips && all.average_chips ? Utf8ToWide(FormatSignedAdaptive(*all.average_chips, 2)) : L"-", !amber_chips},
                {Label::lobby_wins, have_hand_rates ? Utf8ToWide(FormatRate(hand_rate(all.win_count, all.win_per_mille), 3)) : L"-", false},
                {Label::lobby_deal_in, have_hand_rates ? Utf8ToWide(FormatRate(hand_rate(all.deal_in_count, all.deal_in_per_mille), 3)) : L"-", false},
                {Label::lobby_call, have_hand_rates ? Utf8ToWide(FormatRate(hand_rate(all.call_count, all.call_per_mille), 3)) : L"-", false},
                {Label::lobby_reach, have_hand_rates ? Utf8ToWide(FormatRate(hand_rate(all.reach_count, all.reach_per_mille), 3)) : L"-", false},
            }};

            constexpr int col_x[]{335, 402, 493};
            constexpr int col_w[]{57, 81, 62};
            const int grid_top = summary_y + cy + 9;
            const int row_step = cy + 5;
            for (int i = 0; i < 14; ++i) {
                const int col = i / 5;
                const int r = i % 5;
                const int x = col_x[col];
                const int w = col_w[col];
                const int y = grid_top + r * row_step;
                ProfileLine(dc, x, y + cy, x + w, y + cy);
                SetTextColor(dc, items[i].grayed ? kProfileDisabled : kProfileInk);
                RECT cell{x, y, x + w, y + cy};
                const auto *label = Text(items[i].label);
                DrawTextW(dc, label, -1, &cell, DT_LEFT | DT_NOPREFIX);
                DrawTextW(dc, items[i].value.c_str(), static_cast<int>(items[i].value.size()), &cell,
                          DT_RIGHT | DT_NOPREFIX);
            }
        }

        // Exact WC_LOBBY_PROF monthly section (0042cd56..0042db30 + FUN_00433e00).
        const auto month_it = profile.monthly.find(monthly);
        const auto &ms = month_it == profile.monthly.end() ? empty : month_it->second;
        const bool m_three = (monthly & 0x10) != 0;
        const bool m_amber_chips = (monthly & 0x200) != 0;
        const bool m_games = ms.games > 0;
        const auto &mp = ms.place_counts;
        const int mp_sum = std::accumulate(mp.begin(), mp.end(), 0);
        const bool m_raw = m_games && mp_sum == ms.games;

        const auto rank_text = [&](const std::size_t idx, const bool enabled = true) -> std::wstring {
            if (!enabled || idx >= ms.monthly_ranks.size() || ms.monthly_ranks[idx] <= 0) return L"-";
            return std::to_wstring(ms.monthly_ranks[idx]) + Text(Label::lobby_rank_unit);
        };

        const auto draw_monthly_cell = [&](const int x_off, const int y, const int width, const int mid_right,
                                           const wchar_t *label, const std::wstring &right_text,
                                           const std::wstring &mid_text, const bool grayed, const bool dot) {
            const int x = 335 + x_off;
            ProfileLine(dc, x, y + cy, x + width, y + cy);
            SetTextColor(dc, grayed ? kProfileDisabled : kProfileInk);
            RECT cell{x, y, x + width, y + cy};
            if (label && *label) DrawTextW(dc, label, -1, &cell, DT_LEFT | DT_NOPREFIX);
            if (!right_text.empty())
                DrawTextW(dc, right_text.c_str(), static_cast<int>(right_text.size()), &cell, DT_RIGHT | DT_NOPREFIX);
            if (!mid_text.empty() && mid_right > 0) {
                RECT mid_rect{x, y, x + mid_right, y + cy};
                DrawTextW(dc, mid_text.c_str(), static_cast<int>(mid_text.size()), &mid_rect, DT_RIGHT | DT_NOPREFIX);
            }
            if (dot) {
                // Exact 0042d970..0042d99d: 2x2 black square at (320 + x_off + 10, y + cy/2 - 2).
                const RECT square{320 + x_off + 10, y + cy / 2 - 2, 320 + x_off + 12, y + cy / 2};
                FillRect(dc, &square, static_cast<HBRUSH>(GetStockObject(BLACK_BRUSH)));
            }
        };

        // Row 0: Games breakdown (left) + Rate & Rate rank (right).
        const int row0_y = 220;
        std::wstring games_summary = L"-";
        if (m_raw) {
            const bool compact_games = mp[0] >= 100 || mp[1] >= 100 || mp[2] >= 100 || (!m_three && mp[3] >= 100);
            if (m_three) {
                games_summary = std::to_wstring(mp[0]) + L"+" + std::to_wstring(mp[1]) + L"+" + std::to_wstring(mp[2]);
            } else {
                games_summary = std::to_wstring(mp[0]) + L"+" + std::to_wstring(mp[1]) + L"+" +
                                std::to_wstring(mp[2]) + L"+" + std::to_wstring(mp[3]);
            }
            games_summary += compact_games ? (L"=" + std::to_wstring(ms.games))
                                           : (L" = " + std::to_wstring(ms.games) + Text(Label::lobby_games_unit));
        } else if (m_games) {
            games_summary = std::to_wstring(ms.games) + Text(Label::lobby_games_unit);
        }
        std::wstring rate_mid;
        const bool has_rate_rank = ms.monthly_ranks.size() >= 9 && ms.monthly_ranks[8] > 0;
        const int corr_rating = MonthlyCorrespondingRating(profile, monthly);
        if (has_rate_rank && corr_rating > 0) rate_mid = L"R" + std::to_wstring(corr_rating);
        else if (!official && ms.rating > 0) rate_mid = L"R" + std::to_wstring(ms.rating);

        draw_monthly_cell(0, row0_y, 120, 0, nullptr, games_summary, {}, false, false);
        draw_monthly_cell(130, row0_y, 90, 40, nullptr, rank_text(8), rate_mid, false, false);

        // Column sub-headers: 通算 & 平均 (0042d9ac..0042daae).
        const int sub_y = row0_y + cy + 9;
        SetTextColor(dc, kProfileSubheader);
        const UINT old_align = SetTextAlign(dc, TA_RIGHT);
        const auto *total_lbl = Text(Label::lobby_monthly_total);
        const auto *avg_lbl = Text(Label::lobby_monthly_average);
        TextOutW(dc, 335 + 5 + 65, sub_y, total_lbl, static_cast<int>(std::wcslen(total_lbl)));
        TextOutW(dc, 335 + 130 + 40, sub_y, avg_lbl, static_cast<int>(std::wcslen(avg_lbl)));
        SetTextAlign(dc, old_align);
        ProfileLine(dc, 335, sub_y + cy, 335 + 5 + 115, sub_y + cy);
        ProfileLine(dc, 335 + 130, sub_y + cy, 335 + 130 + 90, sub_y + cy);

        // Rows 2..9: 得点, 顺位, 收支, 祝仪 (通算 left, 平均 right).
        const int table_y = sub_y + cy + 4;
        const int m_step = cy + 4;
        const double total_score = ms.has_monthly_raw
            ? ms.total_score
            : (static_cast<double>(ms.average_score_hundredths) * ms.games / 100.0);
        const double avg_m_score = m_games ? total_score / static_cast<double>(ms.games) : 0.0;
        const double place_uma = m_raw
            ? (m_three ? (mp[0] * 30.0 - mp[2] * 30.0) : (mp[0] * 30.0 + mp[1] * 10.0 - mp[2] * 10.0 - mp[3] * 30.0))
            : 0.0;
        const double avg_m_place = m_raw
            ? static_cast<double>(mp[0] + mp[1] * 2 + mp[2] * 3 + mp[3] * 4) / static_cast<double>(ms.games)
            : static_cast<double>(ms.average_place_hundredths) / 100.0;

        draw_monthly_cell(5, table_y, 115, 65, Text(Label::lobby_monthly_score),
                          rank_text(1), m_games ? Utf8ToWide(FormatSignedAdaptive(total_score, 1)) : L"-", false, !m_amber_chips);
        draw_monthly_cell(130, table_y, 90, 40, nullptr,
                          rank_text(2), m_games ? Utf8ToWide(FormatSignedAdaptive(avg_m_score, 2)) : L"-", false, false);

        draw_monthly_cell(5, table_y + m_step, 115, 65, Text(Label::lobby_monthly_place),
                          rank_text(3), m_raw ? Utf8ToWide(FormatFixedTrunc(place_uma, 0, false, "+")) : L"-", false, !m_amber_chips);
        draw_monthly_cell(130, table_y + m_step, 90, 40, nullptr,
                          rank_text(4), m_games ? Utf8ToWide(FormatFixedTrunc(avg_m_place, 2, false, nullptr)) : L"-", false, false);

        const bool have_amber_data = m_amber_chips && m_games && ms.has_amber_monthly;
        draw_monthly_cell(5, table_y + m_step * 2, 115, 65, Text(Label::lobby_monthly_income),
                          rank_text(9, m_amber_chips), have_amber_data ? Utf8ToWide(FormatSignedAdaptive(ms.total_income, 1)) : L"-",
                          !m_amber_chips, m_amber_chips);
        draw_monthly_cell(130, table_y + m_step * 2, 90, 40, nullptr,
                          rank_text(10, m_amber_chips), have_amber_data ? Utf8ToWide(FormatSignedAdaptive(ms.total_income / ms.games, 2)) : L"-",
                          !m_amber_chips, false);

        draw_monthly_cell(5, table_y + m_step * 3, 115, 65, Text(Label::lobby_monthly_chips),
                          rank_text(11, m_amber_chips), have_amber_data ? Utf8ToWide(FormatSignedAdaptive(ms.total_chips, 0)) : L"-",
                          !m_amber_chips, m_amber_chips);
        draw_monthly_cell(130, table_y + m_step * 3, 90, 40, nullptr,
                          rank_text(12, m_amber_chips), have_amber_data ? Utf8ToWide(FormatSignedAdaptive(static_cast<double>(ms.total_chips) / ms.games, 2)) : L"-",
                          !m_amber_chips, false);

        // Row 10: 综合 (0042d3a0..0042d48e).
        const int overall_y = table_y + m_step * 4;
        std::wstring overall_mid = L"-";
        if (ms.monthly_ranks.size() == 9 && ms.monthly_ranks[2] > 0) {
            overall_mid = std::to_wstring(ms.monthly_ranks[1] + ms.monthly_ranks[2] +
                                          ms.monthly_ranks[3] + ms.monthly_ranks[4]);
        } else if (ms.monthly_ranks.size() == 13 && ms.monthly_ranks[10] > 0) {
            overall_mid = std::to_wstring(ms.monthly_ranks[9] + ms.monthly_ranks[10] +
                                          ms.monthly_ranks[11] + ms.monthly_ranks[12]);
        }
        draw_monthly_cell(90, overall_y, 130, 80, Text(Label::lobby_monthly_overall),
                          rank_text(0), overall_mid, false, true);

        // Rows 11..13: 一位率 / 连对率 / 末位率 (0042d5bc..0042d683).
        const int rates_y = overall_y + cy + 9;
        const double top_rate = m_raw ? static_cast<double>(mp[0]) / ms.games
                                      : static_cast<double>(ms.place_per_mille[0]) / 1000.0;
        const double top2_rate = m_raw ? static_cast<double>(mp[0] + mp[1]) / ms.games
                                       : static_cast<double>(ms.place_per_mille[0] + ms.place_per_mille[1]) / 1000.0;
        const double last_rate = m_raw ? static_cast<double>(m_three ? mp[2] : mp[3]) / ms.games
                                       : static_cast<double>(ms.place_per_mille[m_three ? 2 : 3]) / 1000.0;
        draw_monthly_cell(0, rates_y, 105, 59, Text(Label::lobby_monthly_top_rate),
                          rank_text(5), m_games ? Utf8ToWide(FormatRate(top_rate, 3)) : L"-", false, false);
        draw_monthly_cell(115, rates_y, 105, 59, Text(Label::lobby_monthly_top2_rate),
                          rank_text(6, !m_three), !m_three && m_games ? Utf8ToWide(FormatRate(top2_rate, 3)) : L"-", m_three, false);
        draw_monthly_cell(0, rates_y + m_step, 105, 59, Text(Label::lobby_monthly_last_rate),
                          rank_text(7), m_games ? Utf8ToWide(FormatRate(last_rate, 3)) : L"-", false, false);
    }

    void OfflineLobbyView::PaintRules(const HDC dc) {
        const auto &state = vm_.lobby();
        const unsigned index = static_cast<unsigned>(vm_.timing().rule_slot());
        const auto candidate = state.Candidate(vm_.tier(), index);
        const auto type = candidate.type;
        Draw(dc, Text(Label::lobby_rules), {335, 32, 555, 58}, DT_CENTER, kAccent);
        Line(dc, {335, 59, 555, 60});
        Draw(dc, Text(kRows[index / 2]), {335, 68, 555, 91}, DT_CENTER);
        const Label labels[]{(type & 16) ? Label::lobby_three_players : Label::lobby_four_players,
                             (type & 8) ? Label::lobby_south : Label::lobby_east,
                             (type & 4) ? Label::lobby_tanyao_no : Label::lobby_tanyao_yes,
                             (type & 2) ? Label::lobby_aka_no : Label::lobby_aka_yes};
        int y = 104;
        for (const auto label: labels) {
            Draw(dc, Text(label), {345, y, 545, y + 21});
            y += 23;
        }
        if (type & 0x40) Draw(dc, Text((type & 0x1000) ? Label::lobby_light_mode : Label::lobby_fast_mode),
                             {345, y, 545, y + 21});
        if (state.ranked()) Draw(dc, Text(kRequirements[static_cast<unsigned>(vm_.tier())]), {345, 245, 545, 266});
    }

    void OfflineLobbyView::PaintButton(const DRAWITEMSTRUCT &item) {
        auto rect = item.rcItem;
        const unsigned id = item.CtlID;
        const bool tab = id >= kOuter && id < kOuter + std::size(kTabs);
        const bool tier = id >= kTier && id < kTier + std::size(kTiers);
        const bool selected = (tab && id == kOuter + static_cast<unsigned>(vm_.outer_tab())) ||
                              (tier && id == kTier + static_cast<unsigned>(vm_.tier()));
        const bool disabled = (item.itemState & ODS_DISABLED) != 0;
        const bool pressed = (item.itemState & ODS_SELECTED) != 0;
        const bool profile_btn = id == kLifetime || id == kMonthly || id == kProfileExport;
        if (profile_btn && !disabled) {
            // Exact WC_ITEM_BTN gradient (tenhou.exe.c:112696-112722): top half white, bottom half 221..255.
            const int height = rect.bottom - rect.top;
            const RECT top_half{rect.left, rect.top, rect.right, rect.top + height / 2};
            FillRect(item.hDC, &top_half, static_cast<HBRUSH>(GetStockObject(WHITE_BRUSH)));
            const int half = height - height / 2;
            const auto brush = reinterpret_cast<HBRUSH>(GetStockObject(DC_BRUSH));
            for (int row = 0; row < half; ++row) {
                const int shade = 221 + 34 * row / std::max(1, half - 1);
                SetDCBrushColor(item.hDC, RGB(shade, shade, shade));
                const RECT line{rect.left, rect.top + height / 2 + row, rect.right, rect.top + height / 2 + row + 1};
                FillRect(item.hDC, &line, brush);
            }
            SetDCBrushColor(item.hDC, pressed ? RGB(51, 153, 255) : RGB(136, 136, 136));
            FrameRect(item.hDC, &rect, brush);
        } else {
            FillRect(item.hDC, &rect, GetSysColorBrush(disabled ? COLOR_3DFACE :
                                                     selected ? COLOR_WINDOW : COLOR_BTNFACE));
            FrameRect(item.hDC, &rect, GetSysColorBrush(selected || pressed ? COLOR_HIGHLIGHT : COLOR_3DSHADOW));
        }
        const bool dropdown = id == kMenu || id == kPractice || id == kLifetime || id == kMonthly || id == kProfileExport;
        auto text_bounds = rect;
        InflateRect(&text_bounds, id == kLifetime || id == kMonthly ? -6 : -3, -1);
        SelectObject(item.hDC, font_);
        SetBkMode(item.hDC, TRANSPARENT);
        if (dropdown) {
            const int cx = id == kProfileExport ? (rect.left + rect.right) / 2 : rect.right - 9;
            const int cy = (rect.top + rect.bottom) / 2;
            POINT triangle[3]{{cx - 3, cy - 1}, {cx + 3, cy - 1}, {cx, cy + 2}};
            const auto pen = SelectObject(item.hDC, GetStockObject(BLACK_PEN));
            const auto brush = SelectObject(item.hDC, GetStockObject(BLACK_BRUSH));
            Polygon(item.hDC, triangle, 3);
            SelectObject(item.hDC, brush);
            SelectObject(item.hDC, pen);
            text_bounds.right -= 14;
        }
        if (id != kProfileExport) {
            wchar_t text[96]{};
            GetWindowTextW(item.hwndItem, text, static_cast<int>(std::size(text)));
            Draw(item.hDC, text, text_bounds, id == kLifetime || id == kMonthly ? DT_LEFT : DT_CENTER,
                 disabled ? kMuted : selected ? kAccent : profile_btn ? kProfileInk : kInk);
        }
        if (item.itemState & ODS_FOCUS) {
            InflateRect(&rect, -2, -2);
            DrawFocusRect(item.hDC, &rect);
        }
    }

    LRESULT CALLBACK OfflineLobbyView::ButtonProcedure(const HWND window, const UINT msg, const WPARAM wparam, const LPARAM lparam,
                                                        const UINT_PTR subclass, const DWORD_PTR context) {
        auto &self = *reinterpret_cast<OfflineLobbyView *>(context);
        const auto id = static_cast<unsigned>(GetDlgCtrlID(window));
        const int slot = static_cast<int>(id) - static_cast<int>(kQueue);
        if (slot >= 0 && slot < static_cast<int>(kRankedSlots)) {
            if (msg == WM_MOUSEMOVE && self.vm_.outer_tab() == 0 && self.vm_.lobby().ranked() &&
                !self.vm_.lobby().pending() && IsWindowEnabled(window)) {
                TRACKMOUSEEVENT event{sizeof(event), TME_LEAVE, window, 0};
                TrackMouseEvent(&event);
                self.Hover(slot);
            } else if ((msg == WM_MOUSELEAVE || msg == WM_CAPTURECHANGED) && self.vm_.timing().hovered() == slot)
                self.Hover(-1);
        }
        if (msg == WM_NCDESTROY) RemoveWindowSubclass(window, ButtonProcedure, subclass);
        return DefSubclassProc(window, msg, wparam, lparam);
    }

    LRESULT CALLBACK OfflineLobbyView::Procedure(const HWND window, const UINT msg, const WPARAM wparam, const LPARAM lparam) {
        if (msg == WM_NCCREATE) {
            auto *create = reinterpret_cast<CREATESTRUCTW *>(lparam);
            SetWindowLongPtrW(window, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(create->lpCreateParams));
        }
        auto *self = reinterpret_cast<OfflineLobbyView *>(GetWindowLongPtrW(window, GWLP_USERDATA));
        if (!self) return DefWindowProcW(window, msg, wparam, lparam);
        try {
            if (window == self->certificate_) {
                switch (msg) {
                    case WM_ERASEBKGND: return 1;
                    case WM_PAINT:
                        self->certificate_buffer_.Paint(window, [&](const HDC dc) { self->PaintCertification(dc); });
                        return 0;
                    case WM_DRAWITEM:
                        PaintOriginalButton(*reinterpret_cast<DRAWITEMSTRUCT *>(lparam), self->font_, L"确定");
                        return TRUE;
                    case WM_PRINTCLIENT:
                        self->PaintCertification(reinterpret_cast<HDC>(wparam));
                        return 0;
                    case WM_COMMAND:
                        if (LOWORD(wparam) == IDOK) self->ConfirmCertification();
                        return 0;
                    case WM_TIMER:
                        if (wparam != kCertificateTimer) break;
                        if (const auto phase = self->vm_.timing().CertificateStatus(MonotonicMs());
                            phase == OfflineLobbyTiming::CertificatePhase::Finished) {
                            self->SetCertificationVisible(false);
                            SetFocus(self->buttons_.at(kOuter + static_cast<unsigned>(self->vm_.outer_tab())));
                        } else if (phase == OfflineLobbyTiming::CertificatePhase::Ready) {
                            KillTimer(window, kCertificateTimer);
                            ShowWindow(self->certificate_ok_, SW_SHOW);
                            SetFocus(self->certificate_ok_);
                        }
                        InvalidateRect(window, nullptr, FALSE);
                        return 0;
                }
                return DefWindowProcW(window, msg, wparam, lparam);
            }
            const bool panel = window == self->panel_;
            switch (msg) {
                case WM_ERASEBKGND: return 1;
                case WM_PAINT:
                    if (panel) {
                        self->panel_buffer_.Paint(window, [&](const HDC dc) { self->PaintPanel(dc); });
                    } else if (!self->viewport_surface_.PaintWindow(
                                   window, [&](ID2D1RenderTarget &rt, const int w, const int h) {
                                       self->PaintViewportD2D(rt, w, h);
                                   })) {
                        PAINTSTRUCT ps{};
                        const HDC dc = BeginPaint(window, &ps);
                        self->PaintViewport(dc);
                        EndPaint(window, &ps);
                    }
                    return 0;
                case WM_PRINTCLIENT:
                    if (panel) self->PaintPanel(reinterpret_cast<HDC>(wparam));
                    else self->PaintViewport(reinterpret_cast<HDC>(wparam));
                    return 0;
                case WM_DRAWITEM:
                    self->PaintButton(*reinterpret_cast<const DRAWITEMSTRUCT *>(lparam));
                    return TRUE;
                case WM_COMMAND:
                    if (panel && HIWORD(wparam) == BN_CLICKED) self->Command(LOWORD(wparam));
                    return 0;
                case WM_TIMER:
                    if (!self->visible_) return 0;
                    if (wparam == kClockTimer) self->Tick();
                    if (wparam == kMoveTimer) self->CompleteMove();
                    if (wparam == kRulesTimer && self->vm_.timing().AdvanceRules(MonotonicMs())) {
                        KillTimer(window, kRulesTimer);
                        self->Refresh();
                    }
                    return 0;
            }
        } catch (const std::exception &e) {
            self->log_(std::string("OFFLINE LOBBY ERROR ") + e.what());
        }
        return DefWindowProcW(window, msg, wparam, lparam);
    }
}
