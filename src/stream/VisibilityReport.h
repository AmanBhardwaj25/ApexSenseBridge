#pragma once

#include <string>
#include <string_view>
#include <vector>

namespace asb::stream {

// Whether a program that HidHide does not allow can get at the pad.
enum class Seen { Unknown, Hidden, Visible };

// What ApexSenseBridgeCheck.exe, which is such a program, found.
struct VisibilityReport {
    Seen xinput = Seen::Unknown;
    Seen hid = Seen::Unknown;
    // HidHide cannot hide a device from Raw Input, so this one is only told.
    Seen rawInput = Seen::Unknown;
    std::vector<std::string> notes;

    [[nodiscard]] bool hidden() const noexcept {
        return xinput == Seen::Hidden && hid == Seen::Hidden;
    }
    // One plain sentence per method, and the check's notes.
    [[nodiscard]] std::vector<std::string> describe() const;
};

// Lines "xinput=hidden|visible|unknown", "hid=...", "rawinput=..." and
// "note=text". Anything missing or unreadable stays unknown.
[[nodiscard]] VisibilityReport parseVisibility(std::string_view text);

} // namespace asb::stream
