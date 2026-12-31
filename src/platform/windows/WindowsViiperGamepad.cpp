#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#include "controller/ControllerConversion.h"
#include "controller/VirtualController.h"
#include "platform/HidTransport.h"
#include "platform/XInputGamepad.h"

#include <algorithm>
#include <array>
#include <atomic>
#include <chrono>
#include <mutex>
#include <thread>
#include <utility>
#include <vector>

namespace asb::controller {
namespace {

using ViiperHandle = std::uintptr_t;
using ViiperBool = std::uint8_t;

// ABI from VIIPER v0.9.0 lib/viiper (server.go, bus.go, dualshock4.go, xbox360.go).
struct USBServerConfig {
    char* address;
    std::uint64_t connectionTimeoutMilliseconds;
    std::uint64_t deviceHandlerConnectTimeoutMilliseconds;
    std::uint32_t writeBatchFlushIntervalMilliseconds;
};

using NewUSBServerFn = ViiperBool(__cdecl*)(USBServerConfig*, ViiperHandle*, void*);
using CloseUSBServerFn = ViiperBool(__cdecl*)(ViiperHandle);
using CreateUSBBusFn = ViiperBool(__cdecl*)(ViiperHandle, std::uint32_t*);
using RemoveUSBBusFn = ViiperBool(__cdecl*)(ViiperHandle, std::uint32_t);
using CreateDS4DeviceFn = ViiperBool(__cdecl*)(ViiperHandle, ViiperHandle*, std::uint32_t,
                                               ViiperBool, std::uint16_t, std::uint16_t, void*);
using SetDS4DeviceStateFn = ViiperBool(__cdecl*)(ViiperHandle, Ds4DeviceState);
using DS4OutputCallback = void(__cdecl*)(ViiperHandle, std::uint8_t, std::uint8_t, std::uint8_t,
                                         std::uint8_t, std::uint8_t, std::uint8_t, std::uint8_t,
                                         std::uint8_t);
using SetDS4OutputCallbackFn = ViiperBool(__cdecl*)(ViiperHandle, DS4OutputCallback);
using CreateXbox360DeviceFn = ViiperBool(__cdecl*)(ViiperHandle, ViiperHandle*, std::uint32_t,
                                                   ViiperBool, std::uint16_t, std::uint16_t,
                                                   std::uint8_t);
using SetXbox360DeviceStateFn = ViiperBool(__cdecl*)(ViiperHandle, Xbox360DeviceState);
using Xbox360RumbleCallback = void(__cdecl*)(ViiperHandle, std::uint8_t, std::uint8_t);
using SetXbox360RumbleCallbackFn = ViiperBool(__cdecl*)(ViiperHandle, Xbox360RumbleCallback);
using RemoveDeviceFn = ViiperBool(__cdecl*)(ViiperHandle);
using GetASBPatchVersionFn = std::uint32_t(__cdecl*)();

constexpr auto kReadyTimeout = std::chrono::seconds(8);
constexpr auto kRemovalTimeout = std::chrono::seconds(5);
constexpr auto kPollInterval = std::chrono::milliseconds(50);

template <typename Function>
bool resolve(HMODULE library, const char* name, Function& function, std::string& error) {
    function = reinterpret_cast<Function>(GetProcAddress(library, name));
    if (function) return true;
    error = std::string("Integrated libVIIPER is missing the required ") + name + " export.";
    return false;
}

std::filesystem::path defaultLibraryPath() {
    std::vector<wchar_t> buffer(32768);
    const DWORD length = GetModuleFileNameW(nullptr, buffer.data(),
                                            static_cast<DWORD>(buffer.size()));
    if (length == 0 || length >= buffer.size()) return L"libVIIPER.dll";
    return std::filesystem::path(std::wstring(buffer.data(), length)).parent_path() /
           L"libVIIPER.dll";
}

bool listVirtualInterfaces(ControllerType type, std::vector<std::wstring>& paths) {
    std::string error;
    const auto devices = platform::enumerateHidDevices(error);
    if (!error.empty()) return false;
    paths.clear();
    for (const auto& info : devices) {
        if (isVirtualGamepadHid(info, type)) paths.push_back(info.path);
    }
    return true;
}

bool contains(const std::vector<std::wstring>& paths, const std::wstring& path) {
    return std::find(paths.begin(), paths.end(), path) != paths.end();
}

class ViiperGamepad final : public GamepadController {
public:
    explicit ViiperGamepad(std::filesystem::path library) : libraryPath_(std::move(library)) {}
    ~ViiperGamepad() override { close(); }

    bool open(ControllerType type, dualsense::VirtualDualSense::FeedbackHandler handler,
              const std::function<bool()>& stopRequested, std::string& error) override {
        std::string previousError;
        if (!closeAndConfirm(previousError)) {
            error = previousError;
            return false;
        }
        if (type != ControllerType::DualShock4 && type != ControllerType::Xbox360) {
            error = "The gamepad backend only creates DualShock 4 and Xbox 360 controllers.";
            return false;
        }
        if (!load(type, error)) return false;
        type_ = type;
        handler_ = std::move(handler);

        if (!listVirtualInterfaces(type, baseline_)) {
            error = "Could not enumerate HID devices before creating the virtual controller.";
            return false;
        }
        baselineXInput_ = platform::connectedXInputGamepads().size();

        std::array<char, 3> address{':', '0', '\0'};
        USBServerConfig config{};
        config.address = address.data();
        config.connectionTimeoutMilliseconds = 30000;
        config.deviceHandlerConnectTimeoutMilliseconds = 5000;
        config.writeBatchFlushIntervalMilliseconds = 1;
        if (!newServer_(&config, &server_, nullptr) || server_ == 0) {
            error = "Integrated libVIIPER could not start its in-process USB server.";
            return false;
        }
        if (!createBus_(server_, &bus_) || bus_ == 0) {
            error = "Integrated libVIIPER could not create a virtual USB bus.";
            release();
            return false;
        }
        createdAny_ = true;
        const bool created = type == ControllerType::DualShock4
            ? createDs4_(server_, &device_, bus_, 1, kSonyVendorId, kDualShock4ProductId,
                         nullptr) != 0
            : createXbox_(server_, &device_, bus_, 1, kMicrosoftVendorId, kXbox360ProductId,
                          0) != 0;
        if (!created || device_ == 0) {
            error = "Integrated libVIIPER could not create or attach the virtual controller. "
                    "Verify the usbip-win2 UDE driver.";
            device_ = 0;
            release();
            return false;
        }
        setActiveCallbackTarget(this);
        const bool callbackSet = type == ControllerType::DualShock4
            ? setDs4Callback_(device_, &ViiperGamepad::ds4Thunk) != 0
            : setXboxCallback_(device_, &ViiperGamepad::xboxThunk) != 0;
        connected_.store(true, std::memory_order_release);
        std::string inputError;
        if (!callbackSet || !updateInput(dualsense::DualSenseInputState{}, inputError)) {
            error = "Integrated libVIIPER could not initialize the virtual controller.";
            release();
            return false;
        }
        if (!waitUntilReady(stopRequested, error)) {
            release();
            return false;
        }
        error.clear();
        return true;
    }

    bool closeAndConfirm(std::string& error) override {
        release();
        if (!createdAny_) return true;
        const auto deadline = std::chrono::steady_clock::now() + kRemovalTimeout;
        std::vector<std::wstring> present;
        do {
            if (listVirtualInterfaces(type_, present)) {
                // Prefer the interfaces seen at readiness, so that a real pad
                // of the same model plugged in later is not mistaken for ours.
                const bool remaining = std::any_of(
                    present.begin(), present.end(), [this](const std::wstring& path) {
                        return own_.empty() ? !contains(baseline_, path) : contains(own_, path);
                    });
                const bool xinputGone =
                    type_ != ControllerType::Xbox360 || !own_.empty() ||
                    platform::connectedXInputGamepads().size() <= baselineXInput_;
                if (!remaining && xinputGone) {
                    createdAny_ = false;
                    own_.clear();
                    error.clear();
                    return true;
                }
            }
            std::this_thread::sleep_for(kPollInterval);
        } while (std::chrono::steady_clock::now() < deadline);
        error = "The previous virtual controller remained present after removal.";
        return false;
    }

    void close() noexcept override { release(); }

    bool connected() const noexcept override {
        return connected_.load(std::memory_order_acquire);
    }

    bool updateInput(const dualsense::DualSenseInputState& state, std::string& error) override {
        if (!connected() || device_ == 0) {
            error = "The virtual controller is not connected.";
            return false;
        }
        const bool sent = type_ == ControllerType::DualShock4
            ? setDs4State_(device_, toDs4State(state)) != 0
            : setXboxState_(device_, toXbox360State(state)) != 0;
        if (!sent) {
            error = "Integrated libVIIPER could not update controller input.";
            return false;
        }
        ++inputUpdates_;
        error.clear();
        return true;
    }

    std::string backendVersion() const override { return backendVersion_; }
    std::uint64_t inputUpdates() const noexcept override { return inputUpdates_; }
    GamepadOutputStats outputStats(ControllerType type) const noexcept override {
        return type == ControllerType::DualShock4 ? ds4Output_.snapshot()
                                                  : xboxOutput_.snapshot();
    }

private:
    bool load(ControllerType type, std::string& error) {
        if (!library_) {
            const auto path = libraryPath_.empty() ? defaultLibraryPath() : libraryPath_;
            // Never unloaded: the Go runtime does not support it.
            library_ = LoadLibraryExW(path.c_str(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
            if (!library_) {
                error = "Could not load integrated libVIIPER.dll (Win32 error " +
                        std::to_string(GetLastError()) + ").";
                return false;
            }
        }
        const auto patchVersion = reinterpret_cast<GetASBPatchVersionFn>(
            GetProcAddress(library_, "GetVIIPERASBPatchVersion"));
        backendVersion_ = patchVersion
            ? "libVIIPER v0.9.0-asb" + std::to_string(patchVersion()) + " (integrated)"
            : "libVIIPER v0.9.0 (integrated, ASB patch version unavailable)";
        if (!(resolve(library_, "NewUSBServerASBLoopback", newServer_, error) &&
              resolve(library_, "CloseUSBServer", closeServer_, error) &&
              resolve(library_, "CreateUSBBus", createBus_, error) &&
              resolve(library_, "RemoveUSBBus", removeBus_, error))) {
            return false;
        }
        if (type == ControllerType::DualShock4) {
            return resolve(library_, "CreateDS4Device", createDs4_, error) &&
                   resolve(library_, "SetDS4DeviceState", setDs4State_, error) &&
                   resolve(library_, "SetDS4OutputCallback", setDs4Callback_, error) &&
                   resolve(library_, "RemoveDS4Device", removeDs4_, error);
        }
        return resolve(library_, "CreateXbox360Device", createXbox_, error) &&
               resolve(library_, "SetXbox360DeviceState", setXboxState_, error) &&
               resolve(library_, "SetXbox360RumbleCallback", setXboxCallback_, error) &&
               resolve(library_, "RemoveXbox360Device", removeXbox_, error);
    }

    bool waitUntilReady(const std::function<bool()>& stopRequested, std::string& error) {
        const auto deadline = std::chrono::steady_clock::now() + kReadyTimeout;
        std::vector<std::wstring> present;
        do {
            if (stopRequested && stopRequested()) {
                error = "Virtual controller startup was cancelled by a stop request.";
                return false;
            }
            own_.clear();
            if (listVirtualInterfaces(type_, present)) {
                for (const auto& path : present) {
                    if (!contains(baseline_, path)) own_.push_back(path);
                }
            }
            if (!own_.empty() ||
                (type_ == ControllerType::Xbox360 &&
                 platform::connectedXInputGamepads().size() > baselineXInput_)) {
                return true;
            }
            std::this_thread::sleep_for(kPollInterval);
        } while (std::chrono::steady_clock::now() < deadline);
        error = "Windows did not list the new virtual controller in time.";
        return false;
    }

    // Stops callbacks and releases the USB device, bus and server.
    void release() noexcept {
        connected_.store(false, std::memory_order_release);
        if (device_ != 0) {
            if (type_ == ControllerType::DualShock4) {
                (void)setDs4Callback_(device_, nullptr);
            } else {
                (void)setXboxCallback_(device_, nullptr);
            }
        }
        // Waits for a callback that is already running.
        setActiveCallbackTarget(nullptr, this);
        if (device_ != 0) {
            (void)(type_ == ControllerType::DualShock4 ? removeDs4_(device_)
                                                       : removeXbox_(device_));
            device_ = 0;
        }
        if (bus_ != 0 && server_ != 0) (void)removeBus_(server_, bus_);
        bus_ = 0;
        if (server_ != 0) (void)closeServer_(server_);
        server_ = 0;
    }

    // The VIIPER callbacks carry no context pointer. Only one virtual
    // controller exists at a time.
    static std::mutex& callbackMutex() {
        static std::mutex mutex;
        return mutex;
    }
    static ViiperGamepad*& callbackTarget() {
        static ViiperGamepad* target = nullptr;
        return target;
    }
    static void setActiveCallbackTarget(ViiperGamepad* next,
                                        const ViiperGamepad* onlyIf = nullptr) noexcept {
        std::lock_guard lock(callbackMutex());
        if (onlyIf && callbackTarget() != onlyIf) return;
        callbackTarget() = next;
    }

    static void deliverRumble(ViiperHandle handle, ControllerType type, std::uint8_t flags,
                              bool requested, std::uint8_t lowFrequency,
                              std::uint8_t highFrequency) noexcept {
        std::lock_guard lock(callbackMutex());
        auto* target = callbackTarget();
        if (!target || target->device_ != handle) return;
        // Low frequency is the large motor.
        (type == ControllerType::DualShock4 ? target->ds4Output_ : target->xboxOutput_)
            .record(flags, requested, highFrequency, lowFrequency);
        if (!requested || !target->handler_) return;
        dualsense::DualSenseFeedback feedback{};
        feedback.kind = dualsense::FeedbackKind::HidOutput;
        feedback.enableBits1 = 0x01;
        feedback.rumbleLeft = lowFrequency;
        feedback.rumbleRight = highFrequency;
        try {
            target->handler_(feedback);
        } catch (...) {
            // Nothing may cross the libVIIPER C ABI.
        }
    }

    static void __cdecl ds4Thunk(ViiperHandle handle, std::uint8_t flags,
                                 std::uint8_t rumbleSmall, std::uint8_t rumbleLarge,
                                 std::uint8_t, std::uint8_t, std::uint8_t, std::uint8_t,
                                 std::uint8_t) noexcept {
        // As on a real pad, the motor bytes only count when bit 0 is set.
        deliverRumble(handle, ControllerType::DualShock4, flags, (flags & 0x01) != 0,
                      rumbleLarge, rumbleSmall);
    }

    static void __cdecl xboxThunk(ViiperHandle handle, std::uint8_t leftMotor,
                                  std::uint8_t rightMotor) noexcept {
        deliverRumble(handle, ControllerType::Xbox360, 0, true, leftMotor, rightMotor);
    }

    std::filesystem::path libraryPath_;
    HMODULE library_ = nullptr;
    ControllerType type_ = ControllerType::DualShock4;
    dualsense::VirtualDualSense::FeedbackHandler handler_;
    std::string backendVersion_;
    ViiperHandle server_ = 0;
    std::uint32_t bus_ = 0;
    ViiperHandle device_ = 0;
    std::atomic_bool connected_{false};
    std::uint64_t inputUpdates_ = 0;
    GamepadOutputCounters ds4Output_;
    GamepadOutputCounters xboxOutput_;
    bool createdAny_ = false;
    std::vector<std::wstring> baseline_;
    std::vector<std::wstring> own_;
    std::size_t baselineXInput_ = 0;

    NewUSBServerFn newServer_ = nullptr;
    CloseUSBServerFn closeServer_ = nullptr;
    CreateUSBBusFn createBus_ = nullptr;
    RemoveUSBBusFn removeBus_ = nullptr;
    CreateDS4DeviceFn createDs4_ = nullptr;
    SetDS4DeviceStateFn setDs4State_ = nullptr;
    SetDS4OutputCallbackFn setDs4Callback_ = nullptr;
    RemoveDeviceFn removeDs4_ = nullptr;
    CreateXbox360DeviceFn createXbox_ = nullptr;
    SetXbox360DeviceStateFn setXboxState_ = nullptr;
    SetXbox360RumbleCallbackFn setXboxCallback_ = nullptr;
    RemoveDeviceFn removeXbox_ = nullptr;
};

} // namespace

std::unique_ptr<GamepadController> createViiperGamepad(std::filesystem::path library) {
    return std::make_unique<ViiperGamepad>(std::move(library));
}

} // namespace asb::controller
