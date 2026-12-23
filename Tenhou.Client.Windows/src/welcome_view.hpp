#pragma once
#include "d2d_canvas.hpp"
#include "resource_pack.hpp"
#include "network_client.hpp"
#include "welcome_view_model.hpp"
#include <windows.h>
#include <functional>
#include <memory>

namespace tenhou {
    class WelcomeView {
    public:
        enum class Action { Settings, Exit, Lobby, Register, ServerChanged };

        WelcomeView(HWND parent, std::function<void(Action)> action,
                    std::function<void(const std::string &)> log);

        ~WelcomeView();

        void Load(const std::filesystem::path &resources, const std::filesystem::path &config,
                  int screen_width, int screen_height);

        void LoadPreferences(const std::filesystem::path &config);

        void Resize(int width, int height);

        void Show(bool visible) const;

        void Capture(HDC dc);

        void Save(const std::filesystem::path &config) const;

        bool Ready() const { return error_.empty() && !banner_.bgra.empty() && !background_.bgra.empty(); }
        HWND Window() const { return viewport_; }

        std::wstring Identity() const;
        std::wstring OfficialIdentity() const;

        std::wstring Password() const;

        std::wstring Nickname() const;

        std::wstring Host() const;

        unsigned Port() const;

        bool OfficialServer() const { return vm_.official_server(); }

        bool HasOfficialId() const;

        void ClearPassword() const;

        char Gender() const { return vm_.gender(); }
        bool Connecting() const { return vm_.connecting(); }

        void SetLoginState(bool connecting, const std::wstring &status);

        void SetHiddenId(bool hidden) const;

    private:
        struct Control;

        static LRESULT CALLBACK ViewProc(HWND, UINT, WPARAM, LPARAM);

        static LRESULT CALLBACK PanelProc(HWND, UINT, WPARAM, LPARAM);

        static LRESULT CALLBACK ButtonProc(HWND, UINT, WPARAM, LPARAM);

        void PaintView(HDC dc);
        void PaintViewD2D(ID2D1RenderTarget &rt, int width, int height);

        void PaintPanel(HDC dc);

        void PaintButton(Control &control, HDC dc) const;

        void Arrange() const;

        void Command(int id);

        void SetGender(char gender) const;

        void SetServer(bool official);

        void SyncModelFromControls() const;

        HWND parent_ = nullptr, viewport_ = nullptr, panel_ = nullptr, edit_ = nullptr;
        HWND password_ = nullptr, nickname_ = nullptr;
        HWND server_ = nullptr, host_ = nullptr, port_ = nullptr, official_id_ = nullptr;
        HFONT font_ = nullptr;
        mutable WelcomeViewModel vm_;
        std::wstring login_status_;
        std::vector<std::unique_ptr<Control> > controls_;
        d2d::WindowSurface view_surface_, panel_surface_;
        Image banner_, background_;
        std::string error_;
        std::function<void(Action)> action_;
        std::function<void(const std::string &)> log_;
    };
} // namespace tenhou
