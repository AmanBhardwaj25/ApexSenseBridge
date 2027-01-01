#include "stream/VisibilityReport.h"

namespace asb::stream {

VisibilityReport parseVisibility(std::string_view text) {
    VisibilityReport report;
    while (!text.empty()) {
        const auto end = text.find('\n');
        auto line = text.substr(0, end);
        text.remove_prefix(end == std::string_view::npos ? text.size() : end + 1);
        if (!line.empty() && line.back() == '\r') line.remove_suffix(1);
        const auto equals = line.find('=');
        if (equals == std::string_view::npos) continue;
        const auto key = line.substr(0, equals);
        const auto value = line.substr(equals + 1);
        const auto seen = value == "hidden" ? Seen::Hidden
                          : value == "visible" ? Seen::Visible : Seen::Unknown;
        if (key == "xinput") report.xinput = seen;
        else if (key == "hid") report.hid = seen;
        else if (key == "rawinput") report.rawInput = seen;
        else if (key == "note") report.notes.emplace_back(value);
    }
    return report;
}

std::vector<std::string> VisibilityReport::describe() const {
    const auto word = [](Seen seen) -> std::string {
        return seen == Seen::Hidden ? "HIDDEN from other programs"
               : seen == Seen::Visible ? "STILL VISIBLE to other programs"
                                       : "NOT CHECKED (unknown)";
    };
    std::vector<std::string> lines{
        "Stream pad check, XInput: " + word(xinput) + ".",
        "Stream pad check, HID and DirectInput: " + word(hid) + ".",
        "Stream pad check, Raw Input: " + word(rawInput) +
            (rawInput == Seen::Visible ? ". HidHide cannot hide a device from Raw Input." : "."),
    };
    for (const auto& note : notes) lines.push_back("Stream pad check, note: " + note);
    return lines;
}

} // namespace asb::stream
