#include "d2d_canvas.hpp"
#include <algorithm>
#include <cmath>
#include <mutex>
#include <string>
#include <tuple>
#include <map>
#include <vector>

namespace tenhou::d2d {
    namespace {
        using Microsoft::WRL::ComPtr;

        struct SharedFactories {
            std::mutex mutex;
            ComPtr<ID2D1Factory1> d2d;
            ComPtr<IDWriteFactory> dwrite;
            std::map<std::tuple<std::wstring, int, int, int, bool, bool>, ComPtr<IDWriteTextFormat>> formats;
        };

        SharedFactories &Factories() {
            static SharedFactories instance;
            return instance;
        }

        const wchar_t *ResolveFace(const wchar_t *face) {
            if (!face || !*face) return L"Segoe UI";
            if (_wcsicmp(face, L"System") == 0) return L"MS UI Gothic";
            return face;
        }

        ComPtr<IDWriteTextFormat> GetTextFormat(const wchar_t *face, const float pixel_size,
                                                const int h_align, const int v_align,
                                                const bool wrap, const bool ellipsis) {
            auto *dw = DWriteFactory();
            if (!dw) return nullptr;
            const std::wstring resolved = ResolveFace(face);
            const int size_tenth = std::max(10, static_cast<int>(std::lround(pixel_size * 10.0f)));
            const auto key = std::make_tuple(resolved, size_tenth, h_align, v_align, wrap, ellipsis);
            auto &shared = Factories();
            std::lock_guard lock(shared.mutex);
            if (const auto it = shared.formats.find(key); it != shared.formats.end()) return it->second;

            ComPtr<IDWriteTextFormat> fmt;
            if (FAILED(dw->CreateTextFormat(resolved.c_str(), nullptr, DWRITE_FONT_WEIGHT_REGULAR,
                                            DWRITE_FONT_STYLE_NORMAL, DWRITE_FONT_STRETCH_NORMAL,
                                            static_cast<float>(size_tenth) / 10.0f, L"", &fmt))) {
                if (FAILED(dw->CreateTextFormat(L"Segoe UI", nullptr, DWRITE_FONT_WEIGHT_REGULAR,
                                                DWRITE_FONT_STYLE_NORMAL, DWRITE_FONT_STRETCH_NORMAL,
                                                static_cast<float>(size_tenth) / 10.0f, L"", &fmt))) {
                    return nullptr;
                }
            }
            fmt->SetTextAlignment(h_align == 1 ? DWRITE_TEXT_ALIGNMENT_CENTER
                                               : h_align == 2 ? DWRITE_TEXT_ALIGNMENT_TRAILING
                                                              : DWRITE_TEXT_ALIGNMENT_LEADING);
            fmt->SetParagraphAlignment(v_align == 1 ? DWRITE_PARAGRAPH_ALIGNMENT_CENTER
                                                    : v_align == 2 ? DWRITE_PARAGRAPH_ALIGNMENT_FAR
                                                                   : DWRITE_PARAGRAPH_ALIGNMENT_NEAR);
            fmt->SetWordWrapping(wrap ? DWRITE_WORD_WRAPPING_WRAP : DWRITE_WORD_WRAPPING_NO_WRAP);
            if (ellipsis && !wrap) {
                DWRITE_TRIMMING trimming{DWRITE_TRIMMING_GRANULARITY_CHARACTER, 0, 0};
                ComPtr<IDWriteInlineObject> sign;
                if (SUCCEEDED(dw->CreateEllipsisTrimmingSign(fmt.Get(), &sign))) {
                    fmt->SetTrimming(&trimming, sign.Get());
                }
            }
            if (shared.formats.size() >= 256) shared.formats.clear();
            shared.formats.emplace(key, fmt);
            return fmt;
        }
    } // namespace

    ID2D1Factory1 *Factory() {
        auto &shared = Factories();
        std::lock_guard lock(shared.mutex);
        if (!shared.d2d) {
            D2D1_FACTORY_OPTIONS options{};
            D2D1CreateFactory(D2D1_FACTORY_TYPE_MULTI_THREADED, __uuidof(ID2D1Factory1), &options,
                              reinterpret_cast<void **>(shared.d2d.GetAddressOf()));
        }
        return shared.d2d.Get();
    }

    IDWriteFactory *DWriteFactory() {
        auto &shared = Factories();
        std::lock_guard lock(shared.mutex);
        if (!shared.dwrite) {
            DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED, __uuidof(IDWriteFactory),
                                reinterpret_cast<IUnknown **>(shared.dwrite.GetAddressOf()));
        }
        return shared.dwrite.Get();
    }

    ComPtr<ID2D1Bitmap> UploadBgra(ID2D1RenderTarget &rt, const Image &image) {
        if (image.width <= 0 || image.height <= 0 || image.bgra.empty()) return nullptr;
        std::vector<std::uint8_t> premul = image.bgra;
        for (std::size_t i = 0; i + 3 < premul.size(); i += 4) {
            const unsigned a = premul[i + 3];
            if (a == 255) continue;
            if (a == 0) {
                premul[i] = premul[i + 1] = premul[i + 2] = 0;
            } else {
                premul[i] = static_cast<std::uint8_t>((premul[i] * a + 127) / 255);
                premul[i + 1] = static_cast<std::uint8_t>((premul[i + 1] * a + 127) / 255);
                premul[i + 2] = static_cast<std::uint8_t>((premul[i + 2] * a + 127) / 255);
            }
        }
        return UploadPbgra(rt, premul.data(), image.width, image.height);
    }

    ComPtr<ID2D1Bitmap> UploadPbgra(ID2D1RenderTarget &rt, const std::uint8_t *pixels,
                                    const int width, const int height) {
        if (!pixels || width <= 0 || height <= 0) return nullptr;
        ComPtr<ID2D1Bitmap> bitmap;
        const auto props = D2D1::BitmapProperties(
            D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_PREMULTIPLIED), 96.0f, 96.0f);
        if (FAILED(rt.CreateBitmap(D2D1::SizeU(static_cast<UINT32>(width), static_cast<UINT32>(height)),
                                   pixels, static_cast<UINT32>(width * 4), props, &bitmap))) {
            return nullptr;
        }
        return bitmap;
    }

    ComPtr<ID2D1Bitmap> UploadOpaqueBgrx(ID2D1RenderTarget &rt, const std::uint8_t *pixels,
                                         const int width, const int height) {
        if (!pixels || width <= 0 || height <= 0) return nullptr;
        ComPtr<ID2D1Bitmap> bitmap;
        const auto props = D2D1::BitmapProperties(
            D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_IGNORE), 96.0f, 96.0f);
        if (FAILED(rt.CreateBitmap(D2D1::SizeU(static_cast<UINT32>(width), static_cast<UINT32>(height)),
                                   pixels, static_cast<UINT32>(width * 4), props, &bitmap))) {
            return nullptr;
        }
        return bitmap;
    }

    void DrawImage(ID2D1RenderTarget &rt, const Image &image, const D2D1_RECT_F dest,
                   const float opacity, const bool linear) {
        const auto bmp = UploadBgra(rt, image);
        if (!bmp) return;
        rt.DrawBitmap(bmp.Get(), dest, opacity,
                      linear ? D2D1_BITMAP_INTERPOLATION_MODE_LINEAR
                             : D2D1_BITMAP_INTERPOLATION_MODE_NEAREST_NEIGHBOR);
    }

    void DrawTextRaster(ID2D1RenderTarget &rt, const TextRaster &raster, const float opacity) {
        if (!raster.pixels || raster.pixels->width <= 0 || raster.pixels->height <= 0 ||
            raster.pixels->bgra.empty()) {
            return;
        }
        const auto bmp = UploadPbgra(rt, raster.pixels->bgra.data(), raster.pixels->width, raster.pixels->height);
        if (!bmp) return;
        const auto dest = RectF(static_cast<float>(raster.bounds.X),
                                static_cast<float>(raster.bounds.Y),
                                static_cast<float>(raster.bounds.Width),
                                static_cast<float>(raster.bounds.Height));
        rt.DrawBitmap(bmp.Get(), dest, opacity, D2D1_BITMAP_INTERPOLATION_MODE_LINEAR);
    }

    void DrawTextRun(ID2D1RenderTarget &rt, TextRenderer &renderer, const TextRenderContext &context,
                     const SceneTextRun &run, const float opacity) {
        const auto raster = renderer.Rasterize(context, run);
        DrawTextRaster(rt, raster, opacity);
    }

    void FillRect(ID2D1RenderTarget &rt, const D2D1_RECT_F rect, const D2D1_COLOR_F color) {
        ComPtr<ID2D1SolidColorBrush> brush;
        if (SUCCEEDED(rt.CreateSolidColorBrush(color, &brush))) rt.FillRectangle(rect, brush.Get());
    }

    void DrawRect(ID2D1RenderTarget &rt, const D2D1_RECT_F rect, const D2D1_COLOR_F color, const float stroke) {
        ComPtr<ID2D1SolidColorBrush> brush;
        if (SUCCEEDED(rt.CreateSolidColorBrush(color, &brush))) {
            const float half = stroke * 0.5f;
            rt.DrawRectangle(D2D1::RectF(rect.left + half, rect.top + half,
                                         rect.right - half, rect.bottom - half),
                             brush.Get(), stroke);
        }
    }

    void DrawLine(ID2D1RenderTarget &rt, const D2D1_POINT_2F a, const D2D1_POINT_2F b,
                  const D2D1_COLOR_F color, const float stroke) {
        ComPtr<ID2D1SolidColorBrush> brush;
        if (SUCCEEDED(rt.CreateSolidColorBrush(color, &brush))) rt.DrawLine(a, b, brush.Get(), stroke);
    }

    void FillVerticalGradient(ID2D1RenderTarget &rt, const D2D1_RECT_F rect,
                              const D2D1_COLOR_F top, const D2D1_COLOR_F bottom) {
        const D2D1_GRADIENT_STOP stops[]{{0.0f, top}, {1.0f, bottom}};
        ComPtr<ID2D1GradientStopCollection> collection;
        if (FAILED(rt.CreateGradientStopCollection(stops, 2, &collection))) return;
        ComPtr<ID2D1LinearGradientBrush> brush;
        if (SUCCEEDED(rt.CreateLinearGradientBrush(
                D2D1::LinearGradientBrushProperties(D2D1::Point2F(rect.left, rect.top),
                                                    D2D1::Point2F(rect.left, rect.bottom)),
                collection.Get(), &brush))) {
            rt.FillRectangle(rect, brush.Get());
        }
    }

    void DrawTextString(ID2D1RenderTarget &rt, const std::wstring_view text, const D2D1_RECT_F rect,
                        const float pixel_size, const wchar_t *face, const D2D1_COLOR_F color,
                        const int h_align, const int v_align, const bool wrap,
                        const bool ellipsis, const bool clip) {
        if (text.empty()) return;
        auto *dw = DWriteFactory();
        const auto fmt = GetTextFormat(face, pixel_size, h_align, v_align, wrap, ellipsis);
        if (!dw || !fmt) return;
        const float max_w = std::max(1.0f, rect.right - rect.left);
        const float max_h = std::max(1.0f, rect.bottom - rect.top);
        ComPtr<IDWriteTextLayout> layout;
        if (FAILED(dw->CreateTextLayout(text.data(), static_cast<UINT32>(text.size()),
                                        fmt.Get(), max_w, max_h, &layout))) {
            return;
        }
        ComPtr<ID2D1SolidColorBrush> brush;
        if (FAILED(rt.CreateSolidColorBrush(color, &brush))) return;
        const D2D1_DRAW_TEXT_OPTIONS options = clip ? D2D1_DRAW_TEXT_OPTIONS_CLIP : D2D1_DRAW_TEXT_OPTIONS_NONE;
        rt.DrawTextLayout(D2D1::Point2F(rect.left, rect.top), layout.Get(), brush.Get(), options);
    }

    void WindowSurface::Reset() {
        hwnd_target_.Reset();
        dc_target_.Reset();
        hwnd_ = nullptr;
        hwnd_w_ = hwnd_h_ = 0;
    }

    bool WindowSurface::EnsureHwndTarget(const HWND window, const int width, const int height) {
        auto *factory = Factory();
        if (!factory || !window || width <= 0 || height <= 0) return false;
        if (hwnd_target_ && hwnd_ == window) {
            if (hwnd_w_ != width || hwnd_h_ != height) {
                if (FAILED(hwnd_target_->Resize(D2D1::SizeU(static_cast<UINT32>(width),
                                                            static_cast<UINT32>(height))))) {
                    hwnd_target_.Reset();
                } else {
                    hwnd_w_ = width;
                    hwnd_h_ = height;
                }
            }
            if (hwnd_target_) return true;
        }
        hwnd_target_.Reset();
        const auto rt_props = D2D1::RenderTargetProperties(
            D2D1_RENDER_TARGET_TYPE_DEFAULT,
            D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_PREMULTIPLIED),
            96.0f, 96.0f);
        const auto hwnd_props = D2D1::HwndRenderTargetProperties(
            window, D2D1::SizeU(static_cast<UINT32>(width), static_cast<UINT32>(height)),
            D2D1_PRESENT_OPTIONS_NONE);
        if (FAILED(factory->CreateHwndRenderTarget(rt_props, hwnd_props, &hwnd_target_))) return false;
        hwnd_target_->SetDpi(96.0f, 96.0f);
        hwnd_ = window;
        hwnd_w_ = width;
        hwnd_h_ = height;
        return true;
    }

    bool WindowSurface::EnsureDcTarget() {
        if (dc_target_) return true;
        auto *factory = Factory();
        if (!factory) return false;
        const auto props = D2D1::RenderTargetProperties(
            D2D1_RENDER_TARGET_TYPE_DEFAULT,
            D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_PREMULTIPLIED),
            96.0f, 96.0f);
        if (FAILED(factory->CreateDCRenderTarget(&props, &dc_target_))) return false;
        dc_target_->SetDpi(96.0f, 96.0f);
        return true;
    }

    bool WindowSurface::PaintWindow(const HWND window, const DrawFn &draw) {
        RECT r{};
        if (!window || !GetClientRect(window, &r)) return false;
        const int w = r.right - r.left, h = r.bottom - r.top;
        if (w <= 0 || h <= 0) {
            ValidateRect(window, nullptr);
            return true;
        }
        for (int attempt = 0; attempt < 2; ++attempt) {
            if (!EnsureHwndTarget(window, w, h)) return false;
            hwnd_target_->BeginDraw();
            hwnd_target_->SetTransform(D2D1::Matrix3x2F::Identity());
            draw(*hwnd_target_.Get(), w, h);
            const HRESULT hr = hwnd_target_->EndDraw();
            if (SUCCEEDED(hr)) {
                ValidateRect(window, nullptr);
                return true;
            }
            if (hr == D2DERR_RECREATE_TARGET) {
                hwnd_target_.Reset();
                continue;
            }
            return false;
        }
        return false;
    }

    bool WindowSurface::PaintDc(const HDC dc, const RECT bounds, const DrawFn &draw) {
        const int w = bounds.right - bounds.left, h = bounds.bottom - bounds.top;
        if (!dc || w <= 0 || h <= 0) return false;
        for (int attempt = 0; attempt < 2; ++attempt) {
            if (!EnsureDcTarget()) return false;
            if (FAILED(dc_target_->BindDC(dc, &bounds))) return false;
            dc_target_->BeginDraw();
            dc_target_->SetTransform(D2D1::Matrix3x2F::Identity());
            draw(*dc_target_.Get(), w, h);
            const HRESULT hr = dc_target_->EndDraw();
            if (SUCCEEDED(hr)) return true;
            if (hr == D2DERR_RECREATE_TARGET) {
                dc_target_.Reset();
                continue;
            }
            return false;
        }
        return false;
    }
} // namespace tenhou::d2d
