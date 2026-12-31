#include "mapping/ProfileParser.h"

#include <algorithm>
#include <bit>
#include <charconv>

namespace asb::mapping {
namespace {

std::vector<std::string_view> split(std::string_view text, char separator, bool skipEmpty) {
    std::vector<std::string_view> parts;
    std::size_t start = 0;
    while (start <= text.size()) {
        auto end = text.find(separator, start);
        if (end == std::string_view::npos) end = text.size();
        if (!skipEmpty || end > start) parts.push_back(text.substr(start, end - start));
        start = end + 1;
    }
    return parts;
}

bool number(std::string_view text, long long minimum, long long maximum, long long& value,
            int base = 10) {
    const auto* end = text.data() + text.size();
    const auto result = std::from_chars(text.data(), end, value, base);
    return !text.empty() && result.ec == std::errc{} && result.ptr == end &&
           value >= minimum && value <= maximum;
}

bool keyValue(std::string_view token, std::string_view& key, std::string_view& value) {
    const auto equals = token.find('=');
    if (equals == std::string_view::npos) return false;
    key = token.substr(0, equals);
    value = token.substr(equals + 1);
    return true;
}

bool sourceIndex(std::string_view name, unsigned& index) {
    const auto found = std::find(kSourceNames.begin(), kSourceNames.end(), name);
    if (found == kSourceNames.end()) return false;
    index = static_cast<unsigned>(found - kSourceNames.begin());
    return true;
}

bool sourceSet(std::string_view text, std::uint32_t& mask, std::string& error,
               bool output = false) {
    mask = 0;
    for (const auto name : split(text, '+', false)) {
        unsigned index = 0;
        if (output && name == "Mute") {
            index = static_cast<unsigned>(kPadMute);
        } else if (!sourceIndex(name, index)) {
            error = "unknown button";
            return false;
        }
        if ((mask & sourceBit(index)) != 0) {
            error = "a button is listed twice";
            return false;
        }
        mask |= sourceBit(index);
    }
    return true;
}

// Hex virtual key; 0Dn is number pad Enter. Mouse buttons are not keys.
bool keyCode(std::string_view text, std::uint16_t& code) {
    std::uint16_t numpad = 0;
    if (!text.empty() && text.back() == 'n') {
        numpad = kNumpadBit;
        text.remove_suffix(1);
        if (text.size() != 2) return false;
    }
    long long vk = 0;
    if (text.size() > 2 || !number(text, 0x01, 0xFE, vk, 16)) return false;
    // 07 is not a key either.
    if (vk == 0x01 || vk == 0x02 || (vk >= 0x04 && vk <= 0x07)) return false;
    code = static_cast<std::uint16_t>(vk | numpad);
    return numpad == 0 || code == kNumpadEnter;
}

bool parseAction(std::string_view text, Action& action, std::string& error) {
    if (text == "none") return true;
    const auto colon = text.find(':');
    if (colon == std::string_view::npos) {
        error = "unknown action";
        return false;
    }
    const auto kind = text.substr(0, colon);
    const auto value = text.substr(colon + 1);
    if (kind == "pad") {
        action.kind = ActionKind::Pad;
        if (!sourceSet(value, action.pad, error, true)) return false;
        if (std::popcount(action.pad) > 2) {
            error = "pad: takes at most 2 buttons";
            return false;
        }
        const auto rear = (sourceBit(kSourceCount) - 1) & ~(sourceBit(kStandardSourceCount) - 1);
        if ((action.pad & rear) != 0) {
            error = "pad: cannot press M1-M4";
            return false;
        }
        return true;
    }
    if (kind == "key") {
        action.kind = ActionKind::Key;
        for (const auto part : split(value, '+', false)) {
            std::uint16_t code = 0;
            if (!keyCode(part, code)) {
                error = "invalid key code";
                return false;
            }
            if (action.keyCount == action.keys.size()) {
                error = "more than 6 keys";
                return false;
            }
            const auto end = action.keys.begin() + action.keyCount;
            if (std::find(action.keys.begin(), end, code) != end) {
                error = "a key is listed twice";
                return false;
            }
            action.keys[action.keyCount++] = code;
        }
        return true;
    }
    if (kind == "mouse" || kind == "wheel") {
        const bool mouse = kind == "mouse";
        action.kind = mouse ? ActionKind::Mouse : ActionKind::Wheel;
        const std::span<const std::string_view> names =
            mouse ? std::span<const std::string_view>(kMouseNames)
                  : std::span<const std::string_view>(kWheelNames);
        const auto found = std::find(names.begin(), names.end(), value);
        if (found == names.end()) {
            error = mouse ? "unknown mouse button" : "unknown wheel direction";
            return false;
        }
        action.code = static_cast<std::uint8_t>(found - names.begin());
        return true;
    }
    if (kind == "run") {
        action.kind = ActionKind::Run;
        const bool valid = !value.empty() && value.size() <= 32 &&
            std::all_of(value.begin(), value.end(), [](char c) {
                return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') ||
                       (c >= '0' && c <= '9') || c == '_' || c == '-';
            });
        if (!valid) {
            error = "invalid action id";
            return false;
        }
        action.runId = std::string(value);
        return true;
    }
    error = "unknown action";
    return false;
}

bool parseMap(const std::vector<std::string_view>& tokens, Profile& profile,
              std::optional<unsigned> modeSource, std::string& error) {
    if (tokens.size() < 4) {
        error = "MAP needs a button, an activator and an action";
        return false;
    }
    std::uint32_t members = 0;
    if (!sourceSet(tokens[1], members, error)) return false;
    const auto count = std::popcount(members);
    if (count > 4) {
        error = "a shortcut has at most 4 buttons";
        return false;
    }
    static constexpr std::array<std::string_view, kActivatorCount> kActivators{
        "single", "long", "double", "triple", "start", "release"};
    const auto found = std::find(kActivators.begin(), kActivators.end(), tokens[2]);
    if (found == kActivators.end()) {
        error = "unknown activator";
        return false;
    }
    const auto activator = static_cast<Activator>(found - kActivators.begin());
    if (count > 1 && activator == Activator::Triple) {
        error = "a shortcut cannot use triple";
        return false;
    }
    if (modeSource && (members & sourceBit(*modeSource)) != 0 &&
        (count > 1 || activator != Activator::Single)) {
        error = "the mode button can only be used alone with single";
        return false;
    }

    Binding binding;
    binding.present = true;
    if (!parseAction(tokens[3], binding.action, error)) return false;
    bool seenTurbo = false, seenToggle = false, seenHold = false;
    for (std::size_t i = 4; i < tokens.size(); ++i) {
        std::string_view key, value;
        long long parsed = 0;
        if (!keyValue(tokens[i], key, value)) {
            error = "unknown option";
            return false;
        }
        if (key == "turbo" && !seenTurbo) {
            if (!number(value, 40, 2000, parsed)) {
                error = "turbo must be 40-2000";
                return false;
            }
            binding.turboMs = static_cast<std::uint16_t>(parsed);
            seenTurbo = true;
        } else if (key == "toggle" && !seenToggle && number(value, 0, 1, parsed)) {
            binding.toggle = parsed == 1;
            seenToggle = true;
        } else if (key == "hold" && !seenHold && number(value, 0, 1, parsed)) {
            binding.hold = parsed == 1;
            seenHold = true;
            if (binding.hold && activator != Activator::Start) {
                error = "hold=1 is only for start";
                return false;
            }
        } else {
            error = "unknown option";
            return false;
        }
    }

    Control* control = nullptr;
    if (count == 1) {
        control = &profile.controls[static_cast<std::size_t>(std::countr_zero(members))];
    } else {
        for (std::size_t i = kSourceCount; i < profile.controls.size(); ++i) {
            if (profile.controls[i].members == members) control = &profile.controls[i];
        }
        if (!control) {
            profile.controls.push_back(Control{members, {}});
            control = &profile.controls.back();
        }
        profile.shortcutMembers |= members;
    }
    auto& slot = control->bindings[static_cast<std::size_t>(activator)];
    if (slot.present) {
        error = "duplicate MAP";
        return false;
    }
    slot = std::move(binding);
    profile.managed |= members;
    return true;
}

bool parseCurve(std::string_view value, Curve& curve) {
    const auto parts = split(value, ',', false);
    if (parts.size() != curve.size()) return false;
    for (std::size_t i = 0; i < parts.size(); ++i) {
        long long parsed = 0;
        if (!number(parts[i], 0, 100, parsed)) return false;
        curve[i] = static_cast<std::uint8_t>(parsed);
    }
    if (curve.front() == 0 || curve[curve.size() - 2] == 100) return false;
    for (std::size_t i = 2; i < curve.size(); i += 2) {
        if (curve[i] <= curve[i - 2] || curve[i + 1] < curve[i - 1]) return false;
    }
    return true;
}

bool integer(std::string_view value, int minimum, int maximum, int& target) {
    long long parsed = 0;
    if (!number(value, minimum, maximum, parsed)) return false;
    target = static_cast<int>(parsed);
    return true;
}

bool flag(std::string_view value, bool& target) {
    int parsed = 0;
    if (!integer(value, 0, 1, parsed)) return false;
    target = parsed == 1;
    return true;
}

// Reads key=value tokens; each key at most once.
template <typename Apply>
bool settings(const std::vector<std::string_view>& tokens, std::size_t first,
              std::string& error, Apply apply) {
    std::vector<std::string_view> seen;
    for (std::size_t i = first; i < tokens.size(); ++i) {
        std::string_view key, value;
        if (!keyValue(tokens[i], key, value) ||
            std::find(seen.begin(), seen.end(), key) != seen.end() || !apply(key, value)) {
            error = "invalid setting " + std::string(tokens[i].substr(0, 40));
            return false;
        }
        seen.push_back(key);
    }
    return true;
}

} // namespace

std::shared_ptr<const Profile> parseProfile(
    std::span<const std::string> lines, std::uint32_t revision,
    std::optional<unsigned> modeSource, ParseError& error) {
    auto profile = std::make_shared<Profile>();
    profile->revision = revision;
    profile->controls.resize(kSourceCount);
    for (std::size_t i = 0; i < kSourceCount; ++i) profile->controls[i].members = sourceBit(i);
    std::vector<std::string> seenOnce;
    error = {};

    for (std::size_t index = 0; index < lines.size(); ++index) {
        error.line = index + 1;
        const std::string_view line = lines[index];
        if (index >= kMaximumProfileLines) {
            error.text = "the profile has too many lines";
            return nullptr;
        }
        if (line.size() > kMaximumLineBytes) {
            error.text = "the line is too long";
            return nullptr;
        }
        const auto tokens = split(line, ' ', true);
        if (tokens.empty()) continue;
        const auto keyword = tokens[0];
        const auto once = [&](std::string name) {
            if (std::find(seenOnce.begin(), seenOnce.end(), name) != seenOnce.end()) {
                error.text = "duplicate " + name;
                return false;
            }
            seenOnce.push_back(std::move(name));
            return true;
        };
        auto& tuning = profile->tuning;
        bool valid = true;
        if (keyword == "MAP") {
            valid = parseMap(tokens, *profile, modeSource, error.text);
        } else if (keyword == "TIMING") {
            valid = once("TIMING") && settings(tokens, 1, error.text,
                [&](std::string_view key, std::string_view value) {
                    int parsed = 0;
                    if (!integer(value, 1, 10000, parsed)) return false;
                    const auto ms = static_cast<std::uint32_t>(parsed);
                    if (key == "long") profile->timing.longMs = ms;
                    else if (key == "multi") profile->timing.multiMs = ms;
                    else if (key == "shortcut") profile->timing.shortcutMs = ms;
                    else return false;
                    return true;
                });
        } else if (keyword == "STICK" && tokens.size() >= 2 &&
                   (tokens[1] == "left" || tokens[1] == "right")) {
            auto& stick = tokens[1] == "left" ? tuning.left : tuning.right;
            valid = once("STICK " + std::string(tokens[1])) && settings(tokens, 2, error.text,
                [&](std::string_view key, std::string_view value) {
                    if (key == "inner") return integer(value, 0, 90, stick.inner);
                    if (key == "outer") return integer(value, 0, 90, stick.outer);
                    if (key == "anti") return integer(value, 0, 90, stick.anti);
                    if (key == "sens") return integer(value, 10, 400, stick.sensitivity);
                    if (key == "curve") return parseCurve(value, stick.curve);
                    if (key == "invertx") return flag(value, stick.invertX);
                    if (key == "inverty") return flag(value, stick.invertY);
                    if (key == "rotate") return integer(value, -180, 180, stick.rotate);
                    return false;
                });
            if (valid && stick.inner + stick.outer > 95) {
                error.text = "inner + outer leaves less than 5% of travel";
                valid = false;
            }
        } else if (keyword == "TRIGGER" && tokens.size() >= 2 &&
                   (tokens[1] == "left" || tokens[1] == "right")) {
            auto& trigger = tokens[1] == "left" ? tuning.leftTrigger : tuning.rightTrigger;
            valid = once("TRIGGER " + std::string(tokens[1])) && settings(tokens, 2, error.text,
                [&](std::string_view key, std::string_view value) {
                    if (key == "start") return integer(value, 0, 90, trigger.start);
                    if (key == "end") return integer(value, 10, 100, trigger.end);
                    if (key == "curve") return parseCurve(value, trigger.curve);
                    return false;
                });
            if (valid && trigger.end - trigger.start < 5) {
                error.text = "end must be at least 5 above start";
                valid = false;
            }
        } else if (keyword == "STICKSWAP" && tokens.size() == 2) {
            valid = once("STICKSWAP");
            if (valid && !flag(tokens[1], tuning.swapSticks)) {
                error.text = "STICKSWAP takes 0 or 1";
                valid = false;
            }
        } else if (keyword == "GYRO") {
            valid = once("GYRO") && settings(tokens, 1, error.text,
                [&](std::string_view key, std::string_view value) {
                    return key == "sens" && integer(value, 25, 400, tuning.gyroSensitivity);
                });
        } else {
            error.text = "unknown line";
            valid = false;
        }
        if (!valid) return nullptr;
    }

    // A button with mappings but none for single or start keeps its function.
    for (std::size_t i = 0; i < kStandardSourceCount; ++i) {
        auto& control = profile->controls[i];
        if ((profile->managed & sourceBit(i)) == 0 || control.has(Activator::Single) ||
            control.has(Activator::Start)) {
            continue;
        }
        auto& single = control.bindings[static_cast<std::size_t>(Activator::Single)];
        single.present = single.implicit = true;
        single.action.kind = ActionKind::Pad;
        single.action.pad = sourceBit(i);
    }
    error = {};
    return profile;
}

} // namespace asb::mapping
