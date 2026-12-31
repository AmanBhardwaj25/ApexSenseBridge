#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <timeapi.h>

#include "mapping/KeyStroke.h"
#include "platform/MappingPlatform.h"

#include <array>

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
        } else if (event.type == mapping::OutputEvent::Type::Key) {
            const auto stroke = mapping::keyStroke(
                event.code, MapVirtualKeyW(event.code & 0xFF, MAPVK_VK_TO_VSC_EX));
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

} // namespace

std::unique_ptr<mapping::InputInjector> createKeyboardMouseInjector() {
    return std::make_unique<SendInputInjector>();
}

} // namespace asb::platform
