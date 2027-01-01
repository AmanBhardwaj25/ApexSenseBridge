#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <timeapi.h>

#include "mapping/KeyStroke.h"
#include "mapping/VirtualHidInjector.h"
#include "platform/MappingPlatform.h"
#include "platform/windows/WindowsViiperServer.h"

#include <array>
#include <atomic>
#include <chrono>
#include <condition_variable>
#include <cwctype>
#include <deque>
#include <mutex>
#include <thread>
#include <vector>

namespace asb::platform {
namespace {

class SendInputInjector final : public mapping::InputInjector {
public:
    bool send(const mapping::OutputEvent& event) noexcept override {
        INPUT input{};
        if (event.type == mapping::OutputEvent::Type::Move) {
            input.type = INPUT_MOUSE;
            input.mi.dwFlags = MOUSEEVENTF_MOVE;
            input.mi.dx = event.x;
            input.mi.dy = event.y;
        } else if (event.type == mapping::OutputEvent::Type::Scroll) {
            std::array<INPUT, 2> wheels{};
            UINT count = 0;
            const auto add = [&](DWORD flags, int delta) {
                if (delta == 0) return;
                wheels[count].type = INPUT_MOUSE;
                wheels[count].mi.dwFlags = flags;
                wheels[count].mi.mouseData = static_cast<DWORD>(delta);
                ++count;
            };
            add(MOUSEEVENTF_WHEEL, event.y);
            add(MOUSEEVENTF_HWHEEL, event.x);
            return count == 0 || SendInput(count, wheels.data(), sizeof(INPUT)) == count;
        } else if (event.type == mapping::OutputEvent::Type::Key ||
                   event.type == mapping::OutputEvent::Type::TrayKey) {
            const auto stroke = event.type == mapping::OutputEvent::Type::TrayKey
                ? mapping::scanStroke(event.code)
                : mapping::keyStroke(event.code,
                                     MapVirtualKeyW(event.code & 0xFF, MAPVK_VK_TO_VSC_EX));
            input.type = INPUT_KEYBOARD;
            if (stroke.useScan) {
                input.ki.wScan = stroke.scan;
                input.ki.dwFlags = KEYEVENTF_SCANCODE |
                                   (stroke.extended ? KEYEVENTF_EXTENDEDKEY : 0);
            } else {
                input.ki.wVk = stroke.vk;
            }
            if (!event.down) input.ki.dwFlags |= KEYEVENTF_KEYUP;
        } else if (event.type == mapping::OutputEvent::Type::Mouse) {
            struct Button { DWORD down, up, data; };
            constexpr std::array<Button, 5> kButtons{{
                {MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP, 0},
                {MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP, 0},
                {MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP, 0},
                {MOUSEEVENTF_XDOWN, MOUSEEVENTF_XUP, XBUTTON1},
                {MOUSEEVENTF_XDOWN, MOUSEEVENTF_XUP, XBUTTON2}}};
            if (event.code >= kButtons.size()) return false;
            input.type = INPUT_MOUSE;
            input.mi.dwFlags = event.down ? kButtons[event.code].down : kButtons[event.code].up;
            input.mi.mouseData = kButtons[event.code].data;
        } else {
            const auto direction = static_cast<mapping::WheelDirection>(event.code);
            const bool horizontal = direction == mapping::WheelDirection::Left ||
                                    direction == mapping::WheelDirection::Right;
            const bool negative = direction == mapping::WheelDirection::Down ||
                                  direction == mapping::WheelDirection::Left;
            input.type = INPUT_MOUSE;
            input.mi.dwFlags = horizontal ? MOUSEEVENTF_HWHEEL : MOUSEEVENTF_WHEEL;
            input.mi.mouseData = static_cast<DWORD>(negative ? -WHEEL_DELTA : WHEEL_DELTA);
        }
        return SendInput(1, &input, sizeof(input)) == 1;
    }

    // Timer waits are about 16 ms long without this.
    void setFineTiming(bool fine) noexcept override {
        if (fine) timeBeginPeriod(1);
        else timeEndPeriod(1);
    }
};

class LogLines {
public:
    void add(std::string line) {
        std::lock_guard lock(mutex_);
        lines_.push_back(std::move(line));
    }
    std::optional<std::string> take() {
        std::lock_guard lock(mutex_);
        if (lines_.empty()) return std::nullopt;
        auto line = std::move(lines_.front());
        lines_.pop_front();
        return line;
    }

private:
    std::mutex mutex_;
    std::deque<std::string> lines_;
};

// ABI from VIIPER v0.9.0 lib/viiper (bus.go, keyboard.go, mouse.go).
using ViiperHandle = std::uintptr_t;
struct KeyboardState {
    std::uint8_t modifiers;
    std::uint8_t keys[32];
};
struct MouseState {
    std::uint8_t buttons;
    std::int16_t x, y, wheel, pan;
};
using CreateBusFn = std::uint8_t(__cdecl*)(ViiperHandle, std::uint32_t*);
using RemoveBusFn = std::uint8_t(__cdecl*)(ViiperHandle, std::uint32_t);
using CreateFn = std::uint8_t(__cdecl*)(ViiperHandle, ViiperHandle*, std::uint32_t,
                                        std::uint8_t, std::uint16_t, std::uint16_t);
using SetKeyboardFn = std::uint8_t(__cdecl*)(ViiperHandle, KeyboardState);
using SetMouseFn = std::uint8_t(__cdecl*)(ViiperHandle, MouseState);
using RemoveFn = std::uint8_t(__cdecl*)(ViiperHandle);
using PatchVersionFn = std::uint32_t(__cdecl*)();

// The first libVIIPER patch whose mouse says nothing while nothing changes.
// Before it, an attached mouse keeps Windows from ever being idle.
constexpr std::uint32_t kQuietMousePatch = 4;
// libVIIPER's own ids for its keyboard and mouse.
constexpr wchar_t kKeyboardId[] = L"VID_2E8A&PID_0010";
constexpr wchar_t kMouseId[] = L"VID_2E8A&PID_0011";

bool listed(const wchar_t* id) {
    UINT count = 0;
    if (GetRawInputDeviceList(nullptr, &count, sizeof(RAWINPUTDEVICELIST)) != 0) return false;
    std::vector<RAWINPUTDEVICELIST> devices(count + 8);
    count = static_cast<UINT>(devices.size());
    const UINT found = GetRawInputDeviceList(devices.data(), &count, sizeof(RAWINPUTDEVICELIST));
    if (found == static_cast<UINT>(-1)) return false;
    for (UINT i = 0; i < found; ++i) {
        std::array<wchar_t, 512> name{};
        UINT size = static_cast<UINT>(name.size() - 1);
        if (GetRawInputDeviceInfoW(devices[i].hDevice, RIDI_DEVICENAME, name.data(), &size) ==
            static_cast<UINT>(-1)) {
            continue;
        }
        for (auto& character : name) character = static_cast<wchar_t>(towupper(character));
        if (std::wstring_view(name.data()).find(id) != std::wstring_view::npos) return true;
    }
    return false;
}

// The devices are created and watched on a thread of their own, so that neither
// the input loop nor the virtual controller waits for them.
class WindowsHidDevices final : public mapping::HidDevices {
public:
    explicit WindowsHidDevices(std::shared_ptr<LogLines> log) : log_(std::move(log)) {
        thread_ = std::thread([this] { run(); });
    }

    ~WindowsHidDevices() override {
        {
            std::lock_guard lock(mutex_);
            stopping_ = true;
        }
        wake_.notify_all();
        thread_.join();
        // Time for the last release to be read.
        Sleep(10);
        release();
    }

    State keyboardState() noexcept override { return keyboardState_.load(); }
    State mouseState() noexcept override { return mouseState_.load(); }

    bool send(const mapping::KeyboardReport& report) noexcept override {
        KeyboardState state{};
        state.modifiers = report.modifiers;
        std::copy(report.keys.begin(), report.keys.end(), state.keys);
        return setKeyboard_(keyboard_, state) != 0;
    }

    bool send(const mapping::MouseReport& report) noexcept override {
        return setMouse_(mouse_, {report.buttons, report.x, report.y, report.wheel,
                                  report.pan}) != 0;
    }

    void pause(Clock::duration duration) noexcept override {
        timeBeginPeriod(1);
        std::this_thread::sleep_for(duration);
        timeEndPeriod(1);
    }

private:
    bool stopRequested(std::chrono::milliseconds wait) {
        std::unique_lock lock(mutex_);
        return wake_.wait_for(lock, wait, [this] { return stopping_; });
    }

    void fail(const char* reason) {
        keyboardState_.store(State::Gone);
        if (mouseState_.load() != State::Off) mouseState_.store(State::Gone);
        log_->add(std::string("Mapping output: SendInput, no virtual keyboard and mouse (") +
                  reason + ").");
    }

    template <typename Function>
    bool resolve(const char* name, Function& function) {
        function = reinterpret_cast<Function>(GetProcAddress(library_, name));
        return function != nullptr;
    }

    // False with a reason when the keyboard cannot be created.
    const char* create() {
        std::array<wchar_t, 32768> own{};
        const DWORD length = GetModuleFileNameW(nullptr, own.data(),
                                                static_cast<DWORD>(own.size()));
        if (length == 0 || length >= own.size()) return "no program folder";
        std::wstring path(own.data(), length);
        path.resize(path.find_last_of(L'\\') + 1);
        path += L"libVIIPER.dll";
        // Never unloaded: the Go runtime does not support it.
        library_ = LoadLibraryExW(path.c_str(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
        if (!library_) return "libVIIPER.dll did not load";
        if (!(resolve("CreateUSBBus", createBus_) && resolve("RemoveUSBBus", removeBus_) &&
              resolve("CreateKeyboardDevice", createKeyboard_) &&
              resolve("SetKeyboardDeviceState", setKeyboard_) &&
              resolve("RemoveKeyboardDevice", removeKeyboard_) &&
              resolve("CreateMouseDevice", createMouse_) &&
              resolve("SetMouseDeviceState", setMouse_) &&
              resolve("RemoveMouseDevice", removeMouse_))) {
            return "libVIIPER.dll has no keyboard and mouse";
        }
        PatchVersionFn version = nullptr;
        if (!resolve("GetVIIPERASBPatchVersion", version) || version() < kQuietMousePatch) {
            mouseState_.store(State::Off);
        }
        server_ = ViiperServer::acquire(library_);
        if (!server_) return "the USB server did not start";
        std::lock_guard changes(ViiperServer::changes());
        if (!createBus_(server_->handle(), &bus_) || bus_ == 0) return "no USB bus";
        if (!createKeyboard_(server_->handle(), &keyboard_, bus_, 1, 0, 0)) {
            keyboard_ = 0;
            return "the keyboard could not be attached";
        }
        if (mouseState_.load() != State::Off &&
            !createMouse_(server_->handle(), &mouse_, bus_, 1, 0, 0)) {
            mouse_ = 0;
            return "the mouse could not be attached";
        }
        return nullptr;
    }

    void run() {
        if (const char* reason = create()) {
            fail(reason);
            return;
        }
        const bool wantMouse = mouseState_.load() != State::Off;
        // Windows needs a moment to list a new device; input before that is lost.
        const auto deadline = Clock::now() + std::chrono::seconds(8);
        while (!listed(kKeyboardId) || (wantMouse && !listed(kMouseId))) {
            if (Clock::now() >= deadline) {
                fail("Windows did not list them in time");
                return;
            }
            if (stopRequested(std::chrono::milliseconds(25))) return;
        }
        keyboardState_.store(State::Ready);
        if (wantMouse) mouseState_.store(State::Ready);
        log_->add(wantMouse
            ? "Mapping output: virtual USB keyboard and mouse."
            : "Mapping output: virtual USB keyboard; mouse by SendInput "
              "(libVIIPER.dll is older than asb4).");

        // A device can go without the library noticing, as after a detach.
        unsigned missing = 0;
        while (!stopRequested(std::chrono::seconds(1))) {
            if (listed(kKeyboardId) && (!wantMouse || listed(kMouseId))) {
                missing = 0;
            } else if (++missing == 2) {
                fail("they were removed");
                return;
            }
        }
    }

    void release() noexcept {
        if (!server_) return;
        std::lock_guard changes(ViiperServer::changes());
        if (keyboard_ != 0) (void)removeKeyboard_(keyboard_);
        if (mouse_ != 0) (void)removeMouse_(mouse_);
        if (bus_ != 0) (void)removeBus_(server_->handle(), bus_);
    }

    std::shared_ptr<LogLines> log_;
    HMODULE library_ = nullptr;
    std::shared_ptr<ViiperServer> server_;
    std::uint32_t bus_ = 0;
    ViiperHandle keyboard_ = 0;
    ViiperHandle mouse_ = 0;
    std::atomic<State> keyboardState_{State::Starting};
    std::atomic<State> mouseState_{State::Starting};
    std::mutex mutex_;
    std::condition_variable wake_;
    bool stopping_ = false;
    std::thread thread_;

    CreateBusFn createBus_ = nullptr;
    RemoveBusFn removeBus_ = nullptr;
    CreateFn createKeyboard_ = nullptr;
    CreateFn createMouse_ = nullptr;
    SetKeyboardFn setKeyboard_ = nullptr;
    SetMouseFn setMouse_ = nullptr;
    RemoveFn removeKeyboard_ = nullptr;
    RemoveFn removeMouse_ = nullptr;
};

} // namespace

bool inputDesktopReachable() noexcept {
    // The secure desktop, of a UAC prompt or the lock screen, refuses this.
    const HDESK desktop = OpenInputDesktop(0, FALSE, DESKTOP_READOBJECTS);
    if (!desktop) return false;
    CloseDesktop(desktop);
    return true;
}

MappingOutput createMappingOutput(bool sendInputOnly) {
    auto log = std::make_shared<LogLines>();
    MappingOutput output;
    output.takeLogLine = [log] { return log->take(); };
    auto sendInput = std::make_unique<SendInputInjector>();
    if (sendInputOnly) {
        log->add("Mapping output: SendInput (--mapping-sendinput).");
        output.injector = std::move(sendInput);
        return output;
    }
    output.injector = std::make_unique<mapping::VirtualHidInjector>(
        std::make_unique<WindowsHidDevices>(log), std::move(sendInput),
        [](std::uint16_t vk) { return MapVirtualKeyW(vk, MAPVK_VK_TO_VSC_EX); });
    return output;
}

} // namespace asb::platform
