#include "controller/VirtualController.h"

namespace asb::controller {

std::unique_ptr<GamepadController> createViiperGamepad(std::filesystem::path) {
    return nullptr;
}

} // namespace asb::controller
