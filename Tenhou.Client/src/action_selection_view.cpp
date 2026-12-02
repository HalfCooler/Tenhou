#include "action_selection_view.hpp"
#include "network_protocol.hpp"
#include "win32_utf.hpp"
#include <algorithm>
#include <stdexcept>

namespace tenhou {
    ActionSelectionView::ActionSelectionView(const HWND parent, std::function<void(std::uint64_t, std::size_t)> submit,
                                             std::function<void()> cancel)
        : submit_(std::move(submit)), cancel_(std::move(cancel)) {
        WNDCLASSEXW wc{sizeof(wc)};
        wc.hInstance = GetModuleHandleW(nullptr);
        wc.lpfnWndProc = Procedure;
        wc.lpszClassName = L"TENHOU_REBUILD_ACTION_SELECTION";
        wc.hCursor = LoadCursor(nullptr, IDC_ARROW);
        if (!RegisterClassExW(&wc) && GetLastError() != ERROR_CLASS_ALREADY_EXISTS) throw std::runtime_error(
            "Cannot register action selection");
        window_ = CreateWindowExW(WS_EX_CONTROLPARENT, wc.lpszClassName, L"", WS_CHILD | WS_CLIPCHILDREN,
                                  0, 0, 1, 1, parent, reinterpret_cast<HMENU>(5600), wc.hInstance, this);
        font_ = CreateFontW(-14, 0, 0, 0, FW_NORMAL, FALSE, FALSE, FALSE, DEFAULT_CHARSET, OUT_DEFAULT_PRECIS,
                            CLIP_DEFAULT_PRECIS,
                            CLEARTYPE_QUALITY, DEFAULT_PITCH, L"MS UI Gothic");
        if (!window_ || !font_) throw std::runtime_error("Cannot create action selection");
        for (int i = 0; i < 9; ++i) {
            buttons_[i] = CreateWindowExW(0, L"BUTTON", i == 6 ? L"◀" : i == 7 ? L"▶" : i == 8 ? L"取消 / Esc" : L"",
                                          WS_CHILD | WS_VISIBLE | WS_TABSTOP | (i < 6 ? BS_OWNERDRAW : BS_PUSHBUTTON),
                                          0, 0, 1, 1, window_,
                                          reinterpret_cast<HMENU>(static_cast<INT_PTR>(5601 + i)), wc.hInstance,
                                          nullptr);
            if (!buttons_[i]) throw std::runtime_error("Cannot create action choice");
            SendMessageW(buttons_[i], WM_SETFONT, reinterpret_cast<WPARAM>(font_), FALSE);
        }
    }

    ActionSelectionView::~ActionSelectionView() {
        d2d_surface_.Reset();
        if (IsWindow(window_)) DestroyWindow(window_);
        if (font_) DeleteObject(font_);
    }

    void ActionSelectionView::Configure(const std::filesystem::path &directory, const int width) {
        directory_ = directory;
        width_ = width;
        artwork_ = {};
        InvalidateRect(window_, nullptr, FALSE);
    }

    void ActionSelectionView::Set(const ActionSelection &s, const ActionSnapshot &a, const OnlineState &game,
                                  const bool visible) {
        if (!visible || s.revision != selection_.revision || s.group != selection_.group) {
            if (const auto capture = GetCapture(); capture && (capture == window_ || IsChild(window_, capture))) {
                SendMessageW(capture, WM_CANCELMODE, 0, 0);
                ReleaseCapture();
            }
            for (const auto button: buttons_) SendMessageW(button, BM_SETSTATE, FALSE, 0);
            if (s.revision != selection_.revision || s.group != selection_.group) page_ = 0;
        }
        selection_ = s;
        actions_ = a;
        selection_.Sync(actions_);
        game_ = game;
        red_ = (game.type & 2) == 0;
        const bool show = visible && selection_.Active() && selection_.group != "riichi" && !selection_.HandSelection();
        ShowWindow(window_, show ? SW_SHOW : SW_HIDE);
        Arrange();
        InvalidateRect(window_, nullptr, FALSE);
    }

    void ActionSelectionView::Move(const RECT bounds) const
    {
        const int w = std::min(720L, std::max(1L, bounds.right - bounds.left - 16));
        const int h = std::min(270L, std::max(1L, bounds.bottom - bounds.top - 16));
        MoveWindow(window_, bounds.left + (bounds.right - bounds.left - w) / 2, bounds.top + (bounds.bottom - bounds.top - h) / 2, w, h, TRUE);
    }

    void ActionSelectionView::Focus() const { if (IsWindowVisible(window_)) SetFocus(buttons_[0]); }

    void ActionSelectionView::Arrange() const {
        if (!buttons_[0]) return;
        RECT r{};
        GetClientRect(window_, &r);
        const int w = std::max(1L, (r.right - 24) / 3), h = std::max(1L, (r.bottom - 70) / 2);
        for (int i = 0; i < 6; ++i) {
            const auto n = page_ * 6 + i;
            const bool valid = n < selection_.indices.size();
            ShowWindow(buttons_[i], valid ? SW_SHOW : SW_HIDE);
            EnableWindow(buttons_[i], valid);
            MoveWindow(buttons_[i], 8 + (i % 3) * w, 30 + (i / 3) * h, w - 4, h - 4, TRUE);
            if (valid) SetWindowTextW(buttons_[i], Utf8ToWide(actions_.choices.at(selection_.indices[n]).label).c_str());
        }
        MoveWindow(buttons_[6], 8, r.bottom - 32, 60, 26, TRUE);
        MoveWindow(buttons_[7], 74, r.bottom - 32, 60, 26, TRUE);
        MoveWindow(buttons_[8], std::max(140L, r.right - 128), r.bottom - 32, 120, 26, TRUE);
        EnableWindow(buttons_[6], page_ > 0);
        EnableWindow(buttons_[7], (page_ + 1) * 6 < selection_.indices.size());
    }

    void ActionSelectionView::Command(const int id) {
        if (id == 5609) {
            cancel_();
            return;
        }
        if (id == 5607 && page_) --page_;
        else if (id == 5608 && (page_ + 1) * 6 < selection_.indices.size()) ++page_;
        else if (id >= 5601 && id <= 5606) {
            if (const auto n = page_ * 6 + id - 5601; n < selection_.indices.size()) submit_(selection_.revision, selection_.indices[n]);
            return;
        }
        Arrange();
        Focus();
        InvalidateRect(window_, nullptr, FALSE);
    }

    void ActionSelectionView::PaintD2D(ID2D1RenderTarget &rt, const int width, const int) const {
        rt.Clear(d2d::Rgba(20, 40, 40));
        const auto name = selection_.group == "chi" ? L"吃" : selection_.group == "pon" ? L"碰" : L"杠";
        const auto text = std::wstring(name) + L"  —  " + std::to_wstring(page_ + 1) + L" / " + std::to_wstring(
                              std::max<std::size_t>(1, (selection_.indices.size() + 5) / 6));
        d2d::DrawTextString(rt, text, d2d::RectF(8.0f, 5.0f, static_cast<float>(std::max(1, width - 16)), 23.0f),
                      14.0f, L"MS UI Gothic", d2d::Rgba(255, 244, 210), 0, 0, false, true, true);
    }

    void ActionSelectionView::Paint(const HDC dc) {
        RECT r{};
        GetClientRect(window_, &r);
        d2d_surface_.PaintDc(dc, r, [&](ID2D1RenderTarget &rt, const int w, const int h) {
            PaintD2D(rt, w, h);
        });
    }

    void ActionSelectionView::PaintChoice(const DRAWITEMSTRUCT &item) {
        const auto n = page_ * 6 + item.CtlID - 5601;
        if (n >= selection_.indices.size()) return;
        const auto &a = actions_.choices.at(selection_.indices[n]);
        RECT r = item.rcItem;
        d2d_surface_.PaintDc(item.hDC, r, [&](ID2D1RenderTarget &rt, const int bw, const int bh) {
            rt.Clear((item.itemState & ODS_SELECTED) ? d2d::Rgba(62, 100, 85) : d2d::Rgba(38, 67, 62));
            try {
                if (!artwork_.width()) artwork_.Load(directory_, width_);
                const auto tiles = BuildCandidateTiles(a, game_);
                const int w = std::min(36, (bw - 16) / std::max(1, static_cast<int>(tiles.size())));
                const int h = std::min(54, bh - 28);
                for (std::size_t i = 0; i < tiles.size(); ++i) {
                    const auto &im = artwork_.Get({'k', 0, tiles[i].tile, 0}, red_).image;
                    const auto dest = d2d::RectF(static_cast<float>(8 + static_cast<int>(i) * w), 3.0f,
                                                 static_cast<float>(w), static_cast<float>(h));
                    d2d::DrawImage(rt, im, dest);
                    if (tiles[i].context) {
                        d2d::DrawRect(rt, dest, d2d::Rgba(255, 210, 100), 2.0f);
                    }
                }
                const auto caption = a.kind == "closed_kan" ? L"暗杠" : a.kind == "added_kan" ? L"补杠" :
                    a.kind == "open_kan" ? L"明杠" : a.kind == "chi" ? L"吃" : L"碰";
                d2d::DrawTextString(rt, caption,
                              d2d::RectF(6.0f, static_cast<float>(bh - 24),
                                         static_cast<float>(std::max(1, bw - 10)), 24.0f),
                              14.0f, L"MS UI Gothic", d2d::Rgba(250, 245, 220), 0, 1, false, true, true);
            } catch (const std::exception &) {
                const auto text = Utf8ToWide(a.label);
                d2d::DrawTextString(rt, text, d2d::RectF(0.0f, 0.0f, static_cast<float>(bw), static_cast<float>(bh)),
                              14.0f, L"MS UI Gothic", d2d::Rgba(250, 245, 220), 0, 0, true, false, true);
            }
        });
        if (item.itemState & ODS_FOCUS) {
            InflateRect(&r, -2, -2);
            DrawFocusRect(item.hDC, &r);
        }
    }

    void ActionSelectionView::Capture(HDC dc) const {
        if (!IsWindowVisible(window_)) return;
        POINT point{};
        MapWindowPoints(window_, GetParent(window_), &point, 1);
        const int saved = SaveDC(dc);
        SetViewportOrgEx(dc, point.x, point.y, nullptr);
        SendMessageW(window_, WM_PRINT, reinterpret_cast<WPARAM>(dc), PRF_CLIENT | PRF_CHILDREN);
        RestoreDC(dc, saved);
    }

    LRESULT CALLBACK ActionSelectionView::Procedure(const HWND w, const UINT m, const WPARAM wp, const LPARAM lp) {
        auto *self = reinterpret_cast<ActionSelectionView *>(GetWindowLongPtrW(w, GWLP_USERDATA));
        if (m == WM_NCCREATE) {
            self = static_cast<ActionSelectionView *>(reinterpret_cast<CREATESTRUCTW *>(lp)->lpCreateParams);
            self->window_ = w;
            SetWindowLongPtrW(w, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(self));
        }
        if (self) {
            switch (m)
            {
            case WM_ERASEBKGND:  return 1;
            case WM_SIZE:        self->Arrange(); return 0;
            case WM_COMMAND:     self->Command(LOWORD(wp)); return 0;
            case WM_DRAWITEM:    self->PaintChoice(*reinterpret_cast<DRAWITEMSTRUCT*>(lp)); return TRUE;
            case WM_PAINT:
                if (!self->d2d_surface_.PaintWindow(w, [&](ID2D1RenderTarget &rt, const int cw, const int ch) {
                        self->PaintD2D(rt, cw, ch);
                    })) {
                    PAINTSTRUCT ps{};
                    const HDC dc = BeginPaint(w, &ps);
                    self->Paint(dc);
                    EndPaint(w, &ps);
                }
                return 0;
            case WM_PRINTCLIENT: self->Paint(reinterpret_cast<HDC>(wp)); return 0;
            default: break;
            }
        }
        return DefWindowProcW(w, m, wp, lp);
    }
} // namespace tenhou
