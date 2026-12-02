#pragma once
#include "resource_pack.hpp"
#include "text_renderer.hpp"
#include <windows.h>
#include <d2d1_1.h>
#include <dwrite.h>
#include <wrl/client.h>
#include <cstdint>
#include <functional>
#include <string_view>

namespace tenhou::d2d {
    ID2D1Factory1 *Factory();
    IDWriteFactory *DWriteFactory();

    inline D2D1_COLOR_F Argb(const std::uint32_t argb) {
        return D2D1::ColorF(
            static_cast<float>((argb >> 16) & 0xffu) / 255.0f,
            static_cast<float>((argb >> 8) & 0xffu) / 255.0f,
            static_cast<float>(argb & 0xffu) / 255.0f,
            static_cast<float>((argb >> 24) & 0xffu) / 255.0f);
    }

    inline D2D1_COLOR_F Rgba(const std::uint8_t r, const std::uint8_t g, const std::uint8_t b,
                             const std::uint8_t a = 255) {
        return D2D1::ColorF(r / 255.0f, g / 255.0f, b / 255.0f, a / 255.0f);
    }

    inline D2D1_RECT_F RectF(const float x, const float y, const float w, const float h) {
        return D2D1::RectF(x, y, x + w, y + h);
    }

    inline D2D1_RECT_F RectFromWin32(const RECT &r) {
        return D2D1::RectF(static_cast<float>(r.left), static_cast<float>(r.top),
                           static_cast<float>(r.right), static_cast<float>(r.bottom));
    }

    Microsoft::WRL::ComPtr<ID2D1Bitmap> UploadBgra(ID2D1RenderTarget &rt, const Image &image);
    Microsoft::WRL::ComPtr<ID2D1Bitmap> UploadPbgra(ID2D1RenderTarget &rt, const std::uint8_t *pixels,
                                                    int width, int height);
    Microsoft::WRL::ComPtr<ID2D1Bitmap> UploadOpaqueBgrx(ID2D1RenderTarget &rt, const std::uint8_t *pixels,
                                                         int width, int height);

    void DrawImage(ID2D1RenderTarget &rt, const Image &image, D2D1_RECT_F dest,
                   float opacity = 1.0f, bool linear = true);
    void DrawTextRaster(ID2D1RenderTarget &rt, const TextRaster &raster, float opacity = 1.0f);
    void DrawTextRun(ID2D1RenderTarget &rt, TextRenderer &renderer, const TextRenderContext &context,
                     const SceneTextRun &run, float opacity = 1.0f);

    void FillRect(ID2D1RenderTarget &rt, D2D1_RECT_F rect, D2D1_COLOR_F color);
    void DrawRect(ID2D1RenderTarget &rt, D2D1_RECT_F rect, D2D1_COLOR_F color, float stroke = 1.0f);
    void DrawLine(ID2D1RenderTarget &rt, D2D1_POINT_2F a, D2D1_POINT_2F b, D2D1_COLOR_F color, float stroke = 1.0f);
    void FillVerticalGradient(ID2D1RenderTarget &rt, D2D1_RECT_F rect, D2D1_COLOR_F top, D2D1_COLOR_F bottom);

    // h_align: 0 = left, 1 = center, 2 = right; v_align: 0 = top, 1 = center, 2 = bottom.
    void DrawTextString(ID2D1RenderTarget &rt, std::wstring_view text, D2D1_RECT_F rect,
                        float pixel_size, const wchar_t *face, D2D1_COLOR_F color,
                        int h_align = 0, int v_align = 0, bool wrap = false,
                        bool ellipsis = true, bool clip = true);

    class WindowSurface {
    public:
        using DrawFn = std::function<void(ID2D1RenderTarget &, int width, int height)>;

        ~WindowSurface() { Reset(); }

        // Renders directly via hardware ID2D1HwndRenderTarget for WM_PAINT.
        bool PaintWindow(HWND window, const DrawFn &draw);

        // Renders into an arbitrary HDC via ID2D1DCRenderTarget (WM_PRINT / WM_PRINTCLIENT / Capture / WM_DRAWITEM).
        bool PaintDc(HDC dc, RECT bounds, const DrawFn &draw);

        void Reset();

    private:
        bool EnsureHwndTarget(HWND window, int width, int height);
        bool EnsureDcTarget();

        HWND hwnd_ = nullptr;
        int hwnd_w_ = 0, hwnd_h_ = 0;
        Microsoft::WRL::ComPtr<ID2D1HwndRenderTarget> hwnd_target_;
        Microsoft::WRL::ComPtr<ID2D1DCRenderTarget> dc_target_;
    };
} // namespace tenhou::d2d
