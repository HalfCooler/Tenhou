#include "match_intro_view.hpp"
#include "resource_manager.hpp"
#include "background.hpp"
#include <algorithm>
#include <cmath>
#include <stdexcept>

namespace tenhou {
    namespace {
        constexpr wchar_t kClass[] = L"TenhouRebuildMatchIntro";

        std::wstring Wide(const std::string &value) {
            const int count = MultiByteToWideChar(CP_UTF8, 0, value.data(), static_cast<int>(value.size()), nullptr, 0);
            std::wstring out(count, L' ');
            if (count) MultiByteToWideChar(CP_UTF8, 0, value.data(), static_cast<int>(value.size()), out.data(), count);
            return out;
        }

        void DrawSprite(ID2D1RenderTarget &rt, DisplayArtwork &artwork, const unsigned id,
                        const float x, const float y, const bool center_x = false, const bool center_y = false) {
            const auto &im = artwork.Get(id);
            const auto logical = artwork.LogicalSize(id);
            const float w = static_cast<float>(logical.width > 0 ? logical.width : im.width);
            const float h = static_cast<float>(logical.height > 0 ? logical.height : im.height);
            const float dx = center_x ? x - w * 0.5f : x;
            const float dy = center_y ? y - h * 0.5f : y;
            d2d::DrawImage(rt, im, d2d::RectF(dx, dy, w, h));
        }
    }

    MatchIntroView::MatchIntroView(const HWND parent, std::function<void()> finished)
        : parent_(parent), finished_(std::move(finished)) {
        const auto instance = reinterpret_cast<HINSTANCE>(GetWindowLongPtrW(parent, GWLP_HINSTANCE));
        WNDCLASSEXW wc{sizeof(wc)};
        wc.hInstance = instance;
        wc.lpfnWndProc = Procedure;
        wc.lpszClassName = kClass;
        wc.hCursor = LoadCursor(nullptr, IDC_ARROW);
        if (!RegisterClassExW(&wc) && GetLastError() != ERROR_CLASS_ALREADY_EXISTS) throw std::runtime_error(
            "Cannot register match introduction");
        window_ = CreateWindowExW(WS_EX_CONTROLPARENT, kClass, L"Match start", WS_CHILD | WS_CLIPCHILDREN,
                                  0, 0, 1, 1, parent, reinterpret_cast<HMENU>(5500), instance, this);
        if (!window_) throw std::runtime_error("Cannot create match introduction");
        ok_ = CreateWindowExW(0, L"BUTTON", L"OK", WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_OWNERDRAW,
                              0, 0, 1, 1, window_, reinterpret_cast<HMENU>(IDOK), instance, nullptr);
        if (!ok_) throw std::runtime_error("Cannot create match introduction OK");
        SetWindowLongPtrW(ok_, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(this));
        ok_procedure_ = reinterpret_cast<WNDPROC>(SetWindowLongPtrW(ok_, GWLP_WNDPROC,
                                                                    reinterpret_cast<LONG_PTR>(OkProcedure)));
        SendMessageW(ok_, WM_SETFONT, reinterpret_cast<WPARAM>(GetStockObject(DEFAULT_GUI_FONT)), FALSE);
    }

    MatchIntroView::~MatchIntroView() {
        Cancel();
        d2d_surface_.Reset();
        if (IsWindow(window_)) DestroyWindow(window_);
    }

    void MatchIntroView::Configure(const std::filesystem::path &directory, const int width) {
        Cancel();
        directory_ = directory;
        width_ = width;
        background_ = {};
        artwork_.Configure(directory, width);
    }

    void MatchIntroView::Move(const RECT bounds) {
        bounds_ = FitNativeCanvas(bounds, width_);
        MoveWindow(window_, bounds_.left, bounds_.top, bounds_.right - bounds_.left, bounds_.bottom - bounds_.top,
                   TRUE);
        Arrange();
        if (active_) HideSiblings();
    }

    void MatchIntroView::HideSiblings() {
        for (HWND child = GetWindow(parent_, GW_CHILD); child; child = GetWindow(child, GW_HWNDNEXT)) {
            if (child == window_ || !(GetWindowLongPtrW(child, GWL_STYLE) & WS_VISIBLE)) continue;
            if (std::find(hidden_.begin(), hidden_.end(), child) == hidden_.end()) hidden_.push_back(child);
            ShowWindow(child, SW_HIDE);
        }
    }

    void MatchIntroView::Arrange() const
    {
        if (!ok_) return;
        RECT r{};
        GetClientRect(window_, &r);
        const float s = r.right / 1024.0f;
        // Screenshot: 540x400 confirmation panel; OK is 55x21, 351 below its top.
        MoveWindow(ok_, static_cast<int>((512 - 23) * s), static_cast<int>((384 - 200 + 351) * s),
                   std::max(1, static_cast<int>(55 * s)), std::max(1, static_cast<int>(21 * s)), TRUE);
    }

    void MatchIntroView::Begin(const ReplayState &state, const unsigned type) {
        if (!state.initialized) return;
        Cancel();
        state_ = state;
        type_ = type;
        seconds_ = kReadySeconds;
        resuming_ = false;
        EnableWindow(ok_, TRUE);
        ShowWindow(ok_, SW_SHOW);
        if (play_sound_) play_sound_(102);
        // Start the visible countdown after first-use sound preparation.
        deadline_ = GetTickCount64() + kReadySeconds * 1000;
        if (!SetTimer(window_, 1, 100, nullptr)) throw std::runtime_error("Cannot start match introduction countdown");
        active_ = true;
        HideSiblings();
        SetWindowPos(window_, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
        SetFocus(ok_);
        InvalidateRect(window_, nullptr, FALSE);
    }

    void MatchIntroView::Resume(const ReplayState &state, const unsigned type) {
        // Original SAIKAI: 004ab91f uses a blank, disabled button and does not
        // post the TAIKYOKU-only 8302 countdown. INIT/REINIT closes the popup.
        const bool beginning = !Resuming();
        if (beginning) {
            Cancel();
            resuming_ = true;
            active_ = true;
            EnableWindow(ok_, FALSE);
            ShowWindow(ok_, SW_HIDE);
        }
        state_ = state;
        type_ = type;
        HideSiblings();
        SetWindowPos(window_, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
        InvalidateRect(window_, nullptr, FALSE);
        // Recovery can finish in the same network dispatch. Present the first
        // waiting frame synchronously; do not add an artificial minimum duration.
        if (beginning) UpdateWindow(window_);
    }

    void MatchIntroView::Cancel() {
        active_ = false;
        resuming_ = false;
        paused_at_ = 0;
        if (window_) {
            KillTimer(window_, 1);
            ShowWindow(window_, SW_HIDE);
        }
        for (HWND child: hidden_) if (IsWindow(child) && GetParent(child) == parent_) ShowWindow(child, SW_SHOW);
        hidden_.clear();
    }

    void MatchIntroView::Finish() {
        if (!active_ || resuming_ || paused_at_) return;
        Cancel();
        SetFocus(parent_);
        if (finished_) finished_();
    }

    void MatchIntroView::PaintOk(const HDC dc, const RECT bounds, const bool pressed) {
        d2d_surface_.PaintDc(dc, bounds, [&](ID2D1RenderTarget &rt, const int w, const int h) {
            const auto full = d2d::RectF(0.0f, 0.0f, static_cast<float>(w), static_cast<float>(h));
            const std::uint8_t top = pressed ? 220 : 255;
            d2d::FillVerticalGradient(rt, full, d2d::Rgba(top, top, top), d2d::Rgba(222, 222, 222));
            d2d::DrawRect(rt, full, d2d::Rgba(150, 150, 150), 1.0f);
            d2d::DrawTextString(rt, L"OK", full, static_cast<float>(h) * 0.57f, L"Segoe UI",
                          d2d::Rgba(20, 20, 20), 1, 1, false, false, true);
        });
    }

    void MatchIntroView::PaintD2D(ID2D1RenderTarget &rt, const int width, const int height) {
        rt.Clear(d2d::Rgba(24, 45, 44));
        try {
            const int h = width_ * 3 / 4;
            if (background_.bgra.empty())
                background_ = BuildBackground(ResourceManager(directory_).Path(AssetId::Background), width_, h);
            const int ui_w = width_ == 1024 ? 1024 : 1440;
            const int ui_h = ui_w * 3 / 4;
            const float sx = static_cast<float>(width) / static_cast<float>(ui_w);
            const float sy = static_cast<float>(height) / static_cast<float>(ui_h);

            d2d::DrawImage(rt, background_, d2d::RectF(0.0f, 0.0f, static_cast<float>(width),
                                                       static_cast<float>(height)));

            rt.SetTransform(D2D1::Matrix3x2F::Scale(sx, sy));
            FinalScene scene(artwork_.Text(), width_ == 1024, GetDpiForWindow(window_));
            if (state_.initialized) {
                const auto hud = BuildOriginalHud(state_, ui_w);
                DrawSprite(rt, artwork_, 589, static_cast<float>(hud.panel[0]), static_cast<float>(hud.panel[1]));
                const float cx = static_cast<float>(hud.center[0]), cy = static_cast<float>(hud.center[1]);
                const float u = hud.scale;
                const TextKey winds[]{TextKey::center_east, TextKey::center_south, TextKey::center_west, TextKey::center_north};
                const TextKey hands[]{TextKey::center_hand_one, TextKey::center_hand_two, TextKey::center_hand_three, TextKey::center_hand_four};
                scene.Text(artwork_.TextRun(winds[state_.round / 4 % 4], cx - 30 * u, cy - 17 * u));
                scene.Text(artwork_.TextRun(hands[state_.round % 4], cx - 10 * u, cy - 17 * u));
                scene.Text(artwork_.TextRun(TextKey::center_hand_unit, cx + 10 * u, cy - 17 * u));
                if (!state_.variant) {
                    DrawSprite(rt, artwork_, 401, cx - 18 * u, cy + 6 * u, false, true);
                    DrawSprite(rt, artwork_, 402, cx + 2 * u, cy + 6 * u, false, true);
                    d2d::DrawTextString(rt, std::to_wstring(state_.sticks),
                                  d2d::RectF(cx - 12 * u, cy - 3 * u, 10 * u, 18 * u),
                                  11 * u, L"System", d2d::Rgba(0, 0, 0), 1, 1, false, false, false);
                    d2d::DrawTextString(rt, std::to_wstring(state_.honba),
                                  d2d::RectF(cx + 8 * u, cy - 3 * u, 10 * u, 18 * u),
                                  11 * u, L"System", d2d::Rgba(0, 0, 0), 1, 1, false, false, false);
                }
            }
            for (int i = 0; i < 4; ++i) {
                const auto r = d2d::RectFromWin32(OriginalAutoButtonRect(ui_w, i));
                d2d::FillVerticalGradient(rt, r, d2d::Argb(0x00000000u), d2d::Argb(0x22000000u));
                d2d::DrawRect(rt, r, d2d::Argb(0x11000000u), 1.0f);
            }
            artwork_.AppendChrome(scene, type_, {true, false, false, false}, state_.variant);
            artwork_.AppendStatus(scene, state_);

            const float u = ui_w == 1440 ? 1.4f : 1.0f;
            const float left = ui_w / 2.0f - 270 * u, top = ui_h / 2.0f - 200 * u;
            const auto panel_rect = d2d::RectF(left, top, 540 * u, 400 * u);
            d2d::FillRect(rt, panel_rect, d2d::Rgba(0, 0, 0, 220));
            d2d::DrawRect(rt, panel_rect, d2d::Rgba(180, 180, 180), 1.0f);

            scene.Text(artwork_.TextRun(resuming_ ? TextKey::title_resume : TextKey::title_match,
                                        left + 270 * u, top + 71 * u, true));
            // Absolute/relative seat 0 stays at the bottom; dealer only changes wind.
            constexpr int xs[]{175, 315, 175, 35}, ys[]{274, 239, 204, 239};
            for (int i: {2, 3, 1, 0}) {
                if (!SeatPresent(state_.seat_mask, i)) continue;
                const float x = left + xs[i] * u, y = top + ys[i] * u;
                d2d::FillVerticalGradient(rt, d2d::RectF(x, y, 190 * u, 42 * u),
                                          d2d::Rgba(34, 34, 34, 255), d2d::Rgba(17, 17, 17, 136));
                d2d::DrawTextString(rt, Wide(state_.players[i].name),
                              d2d::RectF(x + 62 * u, y + 2 * u, 105 * u, 19 * u),
                              (40.0f / 3.0f) * u, L"System", d2d::Rgba(255, 255, 255), 1, 1);
                const auto rank = state_.players[i].rank;
                d2d::DrawTextString(rt, rank < 0 ? L"未提供" : Wide(SeatRankLabel(rank)),
                              d2d::RectF(x + 62 * u, y + 20 * u, 105 * u, 18 * u),
                              (32.0f / 3.0f) * u, L"System", d2d::Rgba(255, 255, 255), 1, 1);
                constexpr TextKey winds[]{TextKey::seat_neutral_east, TextKey::seat_neutral_south,
                                          TextKey::seat_neutral_west, TextKey::seat_neutral_north};
                if (state_.initialized)
                    scene.Text(artwork_.TextRun(winds[SeatWind(state_.seat_mask, state_.dealer, i)],
                                                x + 30 * u, y + 21 * u, true, true));
            }
            if (!resuming_) {
                d2d::DrawTextString(rt, std::to_wstring(seconds_),
                              d2d::RectF(left + 304 * u, top + 350 * u, 16 * u, 10 * u),
                              8 * u, L"System", d2d::Rgba(255, 255, 255), 1, 1, false, false, false);
            }

            rt.SetTransform(D2D1::Matrix3x2F::Identity());
            scene.VisitText(ui_w, ui_h, width, height,
                            [&](TextRenderer &renderer, const TextRenderContext &ctx, const SceneTextRun &run) {
                                d2d::DrawTextRun(rt, renderer, ctx, run, static_cast<float>(run.opacity));
                            });
        } catch (const std::exception &e) {
            rt.SetTransform(D2D1::Matrix3x2F::Identity());
            const auto message = Wide(std::string("Match start artwork failed: ") + e.what());
            d2d::DrawTextString(rt, message,
                          d2d::RectF(12.0f, 12.0f, static_cast<float>(std::max(1, width - 24)),
                                     static_cast<float>(std::max(1, height - 24))),
                          14.0f, L"Segoe UI", d2d::Rgba(255, 190, 160), 0, 0, true, false, true);
        }
    }

    void MatchIntroView::Paint(const HDC dc) {
        RECT r{};
        GetClientRect(window_, &r);
        d2d_surface_.PaintDc(dc, r, [&](ID2D1RenderTarget &rt, const int w, const int h) {
            PaintD2D(rt, w, h);
        });
    }

    void MatchIntroView::Capture(const HDC dc) {
        if (!active_) return;
        const int saved = SaveDC(dc);
        SetViewportOrgEx(dc, bounds_.left, bounds_.top, nullptr);
        Paint(dc);
        if (resuming_) {
            RestoreDC(dc, saved);
            return;
        }
        RECT button{};
        GetWindowRect(ok_, &button);
        MapWindowPoints(nullptr, window_, reinterpret_cast<POINT *>(&button), 2);
        SetViewportOrgEx(dc, bounds_.left + button.left, bounds_.top + button.top, nullptr);
        PaintOk(dc, {0, 0, button.right - button.left, button.bottom - button.top}, false);
        RestoreDC(dc, saved);
    }

LRESULT CALLBACK MatchIntroView::Procedure(const HWND window, const UINT message, const WPARAM wparam, const LPARAM lparam) {
        auto *self = reinterpret_cast<MatchIntroView *>(GetWindowLongPtrW(window, GWLP_USERDATA));
        if (message == WM_NCCREATE) {
            self = static_cast<MatchIntroView *>(reinterpret_cast<CREATESTRUCTW *>(lparam)->lpCreateParams);
            self->window_ = window;
            SetWindowLongPtrW(window, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(self));
        }
        if (self) {
            if (message == WM_ERASEBKGND) return 1;
            if (message == WM_SIZE) {
                self->Arrange();
                return 0;
            }
            if (message == WM_DRAWITEM && wparam == IDOK) {
                const auto &item = *reinterpret_cast<DRAWITEMSTRUCT *>(lparam);
                self->PaintOk(item.hDC, item.rcItem, (item.itemState & ODS_SELECTED) != 0);
                return TRUE;
            }
            if ((message == WM_COMMAND && LOWORD(wparam) == IDOK) || (message == WM_KEYDOWN && wparam == VK_RETURN)) {
                self->Finish();
                return 0;
            }
            if (message == WM_TIMER && self->active_ && !self->resuming_) {
                if (self->paused_at_) return 0;
                const auto now = GetTickCount64();
                if (now >= self->deadline_) self->Finish();
                else {
                    const int seconds = static_cast<int>((self->deadline_ - now + 999) / 1000);
                    if (seconds != self->seconds_) {
                        self->seconds_ = seconds;
                        if (self->play_sound_) self->play_sound_(102);
                        InvalidateRect(window, nullptr, FALSE);
                    }
                }
                return 0;
            }
            if (message == WM_PAINT) {
                if (!self->d2d_surface_.PaintWindow(window, [&](ID2D1RenderTarget &rt, const int w, const int h) {
                        self->PaintD2D(rt, w, h);
                    })) {
                    PAINTSTRUCT ps{};
                    const HDC dc = BeginPaint(window, &ps);
                    self->Paint(dc);
                    EndPaint(window, &ps);
                }
                return 0;
            }
            if (message == WM_PRINTCLIENT) {
                self->Paint(reinterpret_cast<HDC>(wparam));
                return 0;
            }
        }
        return DefWindowProcW(window, message, wparam, lparam);
    }

LRESULT CALLBACK MatchIntroView::OkProcedure(const HWND window, const UINT message, const WPARAM wparam, const LPARAM lparam) {
        auto *self = reinterpret_cast<MatchIntroView *>(GetWindowLongPtrW(window, GWLP_USERDATA));
        if (self) {
            if (message == WM_GETDLGCODE && wparam == VK_RETURN) return DLGC_WANTALLKEYS;
            if (message == WM_KEYDOWN && wparam == VK_RETURN) {
                self->Finish();
                return 0;
            }
            return CallWindowProcW(self->ok_procedure_, window, message, wparam, lparam);
        }
        return DefWindowProcW(window, message, wparam, lparam);
    }
} // namespace tenhou
