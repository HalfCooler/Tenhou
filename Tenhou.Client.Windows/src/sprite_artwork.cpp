#include "sprite_artwork.hpp"
#include "sprite_assets.hpp"
#include <windows.h>
#include <objidl.h>
#include <gdiplus.h>
#include <cstring>
#include <stdexcept>

namespace tenhou {
    const Image *SpriteArtwork::GetSprite(const unsigned id) {
        for (const auto &sprite: kSpriteAssets) if (sprite.id == id) return Get(sprite.asset);
        return nullptr;
    }

    const Image *SpriteArtwork::Get(AssetId id) {
        if (const auto found = images_.find(id); found != images_.end())
            return found->second ? &*found->second : nullptr;
        const auto path = ResourceManager(directory_).Path(id);
        if (!std::filesystem::is_regular_file(path)) {
            if (ResourceManager::Info(id).required) throw std::runtime_error("Missing required sprite artwork");
            images_.emplace(id, std::nullopt); return nullptr;
        }
        Gdiplus::Bitmap bitmap(path.c_str());
        const auto w = bitmap.GetWidth(), h = bitmap.GetHeight();
        if (bitmap.GetLastStatus() != Gdiplus::Ok || !w || !h || w > 4096 || h > 4096)
            throw std::runtime_error("Invalid sprite PNG: " + path.u8string());
        Image image; image.width = static_cast<int>(w); image.height = static_cast<int>(h);
        image.bgra.resize(static_cast<std::size_t>(w) * h * 4);
        Gdiplus::Rect rect(0, 0, image.width, image.height);
        Gdiplus::BitmapData data{};
        if (bitmap.LockBits(&rect, Gdiplus::ImageLockModeRead, PixelFormat32bppARGB, &data) != Gdiplus::Ok)
            throw std::runtime_error("Cannot decode sprite PNG");
        for (unsigned y = 0; y < h; ++y)
            std::memcpy(image.bgra.data() + static_cast<std::size_t>(y) * w * 4,
                static_cast<const BYTE *>(data.Scan0) + static_cast<std::ptrdiff_t>(y) * data.Stride, static_cast<std::size_t>(w) * 4);
        bitmap.UnlockBits(&data);
        return &*images_.emplace(id, std::move(image)).first->second;
    }
}
