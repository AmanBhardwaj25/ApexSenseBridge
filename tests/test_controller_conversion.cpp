#ifdef NDEBUG
#undef NDEBUG
#endif

#include "controller/ControllerConversion.h"
#include "controller/ControllerType.h"

#include <cassert>

int main() {
    using namespace asb::controller;
    using asb::dualsense::DualSenseInputState;
    namespace button = asb::dualsense::button;

    const DualSenseInputState neutral{};
    const auto idleXbox = toXbox360State(neutral);
    assert(idleXbox.buttons == 0 && idleXbox.lt == 0 && idleXbox.rt == 0);
    assert(idleXbox.lx == 0 && idleXbox.ly == 0 && idleXbox.rx == 0 && idleXbox.ry == 0);
    const auto idleDs4 = toDs4State(neutral);
    assert(idleDs4.lx == 0 && idleDs4.ly == 0 && idleDs4.rx == 0 && idleDs4.ry == 0);
    assert(idleDs4.buttons == 0 && idleDs4.dpad == 0 && !idleDs4.touch1Active);

    // Sticks: left/up first, then right/down.
    DualSenseInputState low{};
    low.lx = low.ly = low.rx = low.ry = 0;
    low.l2 = low.r2 = 255;
    DualSenseInputState high{};
    high.lx = high.ly = high.rx = high.ry = 255;
    assert(toXbox360State(low).lx == -32768 && toXbox360State(low).rx == -32768);
    assert(toXbox360State(low).ly == 32767 && toXbox360State(low).ry == 32767);
    assert(toXbox360State(high).lx == 32767 && toXbox360State(high).rx == 32767);
    assert(toXbox360State(high).ly == -32768 && toXbox360State(high).ry == -32768);
    assert(toXbox360State(low).lt == 255 && toXbox360State(low).rt == 255);
    assert(toDs4State(low).lx == -128 && toDs4State(low).ly == -128);
    assert(toDs4State(high).rx == 127 && toDs4State(high).ry == 127);
    assert(toDs4State(low).l2 == 255 && toDs4State(low).r2 == 255);

    const auto xboxButtons = [](std::uint16_t buttons) {
        DualSenseInputState state{};
        state.buttons = buttons;
        return toXbox360State(state).buttons;
    };
    assert(xboxButtons(button::kCross) == xbox::kA);
    assert(xboxButtons(button::kCircle) == xbox::kB);
    assert(xboxButtons(button::kSquare) == xbox::kX);
    assert(xboxButtons(button::kTriangle) == xbox::kY);
    assert(xboxButtons(button::kL1) == xbox::kLeftShoulder);
    assert(xboxButtons(button::kR1) == xbox::kRightShoulder);
    assert(xboxButtons(button::kL3) == xbox::kLeftThumb);
    assert(xboxButtons(button::kR3) == xbox::kRightThumb);
    assert(xboxButtons(button::kCreate) == xbox::kBack);
    assert(xboxButtons(button::kOptions) == xbox::kStart);
    assert(xboxButtons(button::kPs) == xbox::kGuide);
    assert(xboxButtons(button::kTouchpadClick | button::kMute) == 0);

    DualSenseInputState all{};
    all.buttons = 0xFFFF;
    assert(toDs4State(all).buttons == static_cast<std::uint16_t>(0xFFFF & ~button::kMute));

    // Every d-pad mask gives one of eight ways or neutral.
    for (unsigned mask = 0; mask < 16; ++mask) {
        const auto result = eightWayDpad(static_cast<std::uint8_t>(mask));
        assert((result & 0x03) != 0x03 && (result & 0x0C) != 0x0C);
    }
    DualSenseInputState diagonal{};
    diagonal.dpad = 0x01 | 0x08;
    assert(toDs4State(diagonal).dpad == 0x09);
    assert(toXbox360State(diagonal).buttons == (xbox::kDpadUp | xbox::kDpadRight));

    DualSenseInputState motion{};
    motion.gyroX = 16384;
    motion.gyroY = -32768;
    motion.gyroZ = 32767;
    motion.accelX = 8192;
    motion.accelY = -32768;
    motion.accelZ = 32767;
    motion.touch1Active = true;
    motion.touch1X = 1919;
    motion.touch1Y = 1079;
    motion.touch2Active = true;
    motion.touch2X = 4000;
    motion.touch2Y = 540;
    const auto ds4 = toDs4State(motion);
    // 1000 degrees/s: 16384 DualSense counts, 16000 DS4 counts.
    assert(ds4.gyroX == 16000 && ds4.gyroY == -32000 && ds4.gyroZ == 31999);
    assert(ds4.accelX == 8192 && ds4.accelY == -32768 && ds4.accelZ == 32767);
    assert(ds4.touch1Active == 1 && ds4.touch1X == 1919 && ds4.touch1Y == 941);
    assert(ds4.touch2Active == 1 && ds4.touch2X == 1919 && ds4.touch2Y == 471);

    assert(parseControllerType("ds4") == ControllerType::DualShock4);
    assert(parseControllerType("xbox") == ControllerType::Xbox360);
    assert(parseControllerType("dualsense") == ControllerType::DualSense);
    assert(!parseControllerType("x360"));
    assert(!controllerTypeFromValue(0) && !controllerTypeFromValue(4));
    assert(controllerTypeFromValue(3) == ControllerType::Xbox360);
    return 0;
}
