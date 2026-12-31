#include "mapping/ProfileParser.h"

#include <algorithm>
#include <bit>
#include <charconv>
#include <utility>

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

// The rules of run: and menu: IDs.
bool validId(std::string_view value) {
    return !value.empty() && value.size() <= 32 &&
           std::all_of(value.begin(), value.end(), [](char c) {
               return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') ||
                      (c >= '0' && c <= '9') || c == '_' || c == '-';
           });
}

bool parseAction(std::string_view text, bool layout, Action& action, std::string& error) {
    if (text == "none") return true;
    if (text == "mousemode") {
        action.kind = ActionKind::MouseMode;
        return true;
    }
    if (text == "slow") {
        action.kind = ActionKind::Slow;
        if (layout) return true;
        error = "slow is only for the mouse layout";
        return false;
    }
    if (text == "switcher") {
        action.kind = ActionKind::Switcher;
        return true;
    }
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
    if (kind == "run" || kind == "menu") {
        action.kind = kind == "run" ? ActionKind::Run : ActionKind::Menu;
        if (!validId(value)) {
            error = kind == "run" ? "invalid action id" : "invalid menu id";
            return false;
        }
        action.runId = std::string(value);
        return true;
    }
    if (kind == "type") {
        action.kind = ActionKind::Type;
        const auto found = std::find(kTypeNames.begin(), kTypeNames.end(), value);
        if (found == kTypeNames.end()) {
            error = "unknown controller type";
            return false;
        }
        action.code = static_cast<std::uint8_t>(found - kTypeNames.begin());
        return true;
    }
    error = "unknown action";
    return false;
}

// turbo=, toggle= and, for a MAP, hold= from tokens[first] on.
bool parseOptions(const std::vector<std::string_view>& tokens, std::size_t first,
                  bool startPress, Binding& binding, std::string& error) {
    bool seenTurbo = false, seenToggle = false, seenHold = false;
    for (std::size_t i = first; i < tokens.size(); ++i) {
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
            if (binding.hold && !startPress) {
                error = "hold=1 is only for start";
                return false;
            }
        } else {
            error = "unknown option";
            return false;
        }
    }
    if (binding.action.kind == ActionKind::Menu && (seenTurbo || binding.toggle)) {
        error = "menu: takes no turbo or toggle";
        return false;
    }
    if (binding.action.kind == ActionKind::MouseMode && (seenTurbo || binding.toggle || binding.hold)) {
        error = "mousemode takes no turbo, toggle or hold";
        return false;
    }
    if (binding.action.kind == ActionKind::Slow && seenTurbo) {
        error = "slow takes no turbo";
        return false;
    }
    return true;
}

bool parseMap(const std::vector<std::string_view>& tokens, bool layout, Profile& profile,
              std::optional<unsigned> modeSource, std::string& error,
              std::vector<std::pair<std::size_t, std::size_t>>& menuMaps, std::size_t line) {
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
    const bool withMode = modeSource && (members & sourceBit(*modeSource)) != 0;
    if (withMode && count == 1 && activator != Activator::Single) {
        error = "the mode button can only be used alone with single";
        return false;
    }
    // Cross, Circle, Square and Triangle with the mode button change the controller.
    if (withMode && count > 1 && (members & 0x0FU) != 0) {
        error = "the mode button cannot be combined with a face button";
        return false;
    }

    Binding binding;
    binding.present = true;
    if (!parseAction(tokens[3], layout, binding.action, error)) return false;
    if (!parseOptions(tokens, 4, activator == Activator::Start, binding, error)) return false;
    if (binding.action.kind == ActionKind::Switcher) {
        if (activator != Activator::Single) {
            error = "switcher is only for single";
            return false;
        }
        if (binding.turboMs != 0 || binding.toggle || binding.hold) {
            error = "switcher takes no turbo, toggle or hold";
            return false;
        }
        if (withMode && count == 1) {
            error = "the mode button alone cannot be the switcher";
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
    const auto single = static_cast<std::size_t>(Activator::Single);
    const bool switcher = binding.action.kind == ActionKind::Switcher;
    for (std::size_t i = 0; i < kActivatorCount; ++i) {
        const auto& other = control->bindings[i];
        if (i != static_cast<std::size_t>(activator) && other.present &&
            (switcher || (i == single && other.action.kind == ActionKind::Switcher))) {
            error = "a switcher button takes no other activator";
            return false;
        }
    }
    slot = std::move(binding);
    profile.managed |= members;
    if (slot.action.kind == ActionKind::Menu) {
        const auto index = static_cast<std::size_t>(control - profile.controls.data());
        menuMaps.emplace_back(index * kActivatorCount + static_cast<std::size_t>(activator), line);
    }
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

struct PendingEntry {
    bool present = false;
    bool submenu = false;
    Binding binding;
};

struct PendingMenu {
    Menu menu;
    std::size_t line = 0; // of its MENU line, 0 while only entries were seen
    std::size_t firstUse = 0;
    std::array<PendingEntry, kMaximumMenuItems> items{};
    std::array<std::array<PendingEntry, kMaximumSubItems>, kMaximumMenuItems> subitems{};
};

PendingMenu* findMenu(std::vector<std::unique_ptr<PendingMenu>>& menus, std::string_view id) {
    for (auto& pending : menus) {
        if (pending->menu.id == id) return pending.get();
    }
    return nullptr;
}

// The menu of that ID, added when it is new; null when there are too many.
PendingMenu* menuNamed(std::vector<std::unique_ptr<PendingMenu>>& menus, std::string_view id,
                       std::size_t line, std::string& error) {
    if (!validId(id)) {
        error = "invalid menu id";
        return nullptr;
    }
    if (auto* found = findMenu(menus, id)) return found;
    if (menus.size() == kMaximumMenus) {
        error = "at most 16 menus";
        return nullptr;
    }
    menus.push_back(std::make_unique<PendingMenu>());
    menus.back()->menu.id = std::string(id);
    menus.back()->firstUse = line;
    return menus.back().get();
}

bool parseMenu(const std::vector<std::string_view>& tokens, PendingMenu& pending,
               std::optional<unsigned> modeSource, std::string& error) {
    auto& menu = pending.menu;
    const auto choice = [](std::string_view value, std::string_view off, std::string_view on,
                           bool& target) {
        target = value == on;
        return target || value == off;
    };
    const auto button = [&](std::string_view value, unsigned& target) {
        return sourceIndex(value, target) && (!modeSource || target != *modeSource);
    };
    if (!settings(tokens, 2, error, [&](std::string_view key, std::string_view value) {
            if (key == "mode") return choice(value, "hold", "toggle", menu.toggle);
            if (key == "stick") return choice(value, "left", "right", menu.rightStick);
            if (key == "zone") return integer(value, 10, 90, menu.zone);
            if (key == "run") return choice(value, "release", "button", menu.runOnButton);
            if (key == "apply") return button(value, menu.apply);
            if (key == "back") return button(value, menu.back);
            if (key == "close") return flag(value, menu.closeAfter);
            if (key == "keep") return flag(value, menu.keep);
            if (key == "subopen") return choice(value, "button", "delay", menu.subByDelay);
            if (key == "subdelay") {
                int parsed = 0;
                if (!integer(value, 0, 2000, parsed)) return false;
                menu.subDelayMs = static_cast<std::uint32_t>(parsed);
                return true;
            }
            return false;
        })) {
        return false;
    }
    if (menu.apply == menu.back) {
        error = "apply and back must be different buttons";
        return false;
    }
    return true;
}

// ITEM <menu> <n> ... or SUBITEM <menu> <item> <n> ...
bool parseEntry(const std::vector<std::string_view>& tokens, bool nested, bool layout,
                PendingMenu& pending, std::string& error) {
    const std::size_t at = nested ? 4 : 3;
    long long item = 0, subitem = 0;
    if (!number(tokens[2], 1, kMaximumMenuItems, item) ||
        (nested && !number(tokens[3], 1, kMaximumSubItems, subitem))) {
        error = "invalid item number";
        return false;
    }
    const auto index = static_cast<std::size_t>(item - 1);
    auto& entry = nested ? pending.subitems[index][static_cast<std::size_t>(subitem - 1)]
                         : pending.items[index];
    if (entry.present) {
        error = "duplicate item";
        return false;
    }
    entry.present = true;
    if (!nested && tokens[at] == "sub") {
        entry.submenu = true;
        if (tokens.size() == at + 1) return true;
        error = "sub takes no options";
        return false;
    }
    entry.binding.present = true;
    if (!parseAction(tokens[at], layout, entry.binding.action, error)) return false;
    if (entry.binding.action.kind == ActionKind::Menu ||
        entry.binding.action.kind == ActionKind::Switcher) {
        error = "a menu entry cannot open a menu or the switcher";
        return false;
    }
    if (!parseOptions(tokens, at + 1, false, entry.binding, error)) return false;
    return true;
}

// Checks the numbering and gives every entry a control of its own.
bool buildMenu(PendingMenu& pending, Profile& profile, std::string& error) {
    if (pending.line == 0) {
        error = "items of an undefined menu " + pending.menu.id;
        return false;
    }
    const auto add = [&profile](Binding& binding) {
        Control control;
        control.bindings[static_cast<std::size_t>(Activator::Single)] = std::move(binding);
        profile.controls.push_back(std::move(control));
        return profile.controls.size() - 1;
    };
    std::size_t count = 0;
    while (count < kMaximumMenuItems && pending.items[count].present) ++count;
    for (std::size_t i = 0; i < kMaximumMenuItems; ++i) {
        std::size_t entries = 0, highest = 0;
        for (std::size_t s = 0; s < kMaximumSubItems; ++s) {
            if (!pending.subitems[i][s].present) continue;
            ++entries;
            highest = s + 1;
        }
        if (entries != highest) {
            error = "the submenu items have a gap";
            return false;
        }
        const bool submenu = pending.items[i].present && pending.items[i].submenu;
        if (submenu != (entries != 0)) {
            error = submenu ? "a sub item needs SUBITEM lines"
                            : "SUBITEM lines need a sub item";
            return false;
        }
        if (i >= count && pending.items[i].present) {
            error = "the menu items have a gap";
            return false;
        }
    }
    if (count < kMinimumMenuItems) {
        error = "a menu needs 3 to 16 items";
        return false;
    }
    for (std::size_t i = 0; i < count; ++i) {
        MenuItem item;
        if (!pending.items[i].submenu) item.control = add(pending.items[i].binding);
        for (auto& entry : pending.subitems[i]) {
            if (entry.present) item.sub.push_back(add(entry.binding));
        }
        pending.menu.items.push_back(std::move(item));
    }
    return true;
}

} // namespace

std::shared_ptr<const Profile> parseProfile(
    std::span<const std::string> lines, std::uint32_t revision,
    std::optional<unsigned> modeSource, ParseError& error, bool layout) {
    auto profile = std::make_shared<Profile>();
    profile->revision = revision;
    profile->controls.resize(kSourceCount);
    for (std::size_t i = 0; i < kSourceCount; ++i) profile->controls[i].members = sourceBit(i);
    std::vector<std::string> seenOnce;
    std::vector<std::unique_ptr<PendingMenu>> menus;
    std::vector<std::pair<std::size_t, std::size_t>> menuMaps; // binding, line
    error = {};
    if (modeSource) profile->modeBit = sourceBit(*modeSource);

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
            valid = parseMap(tokens, layout, *profile, modeSource, error.text, menuMaps,
                             index + 1);
        } else if (keyword == "MENU" && tokens.size() >= 2) {
            auto* pending = menuNamed(menus, tokens[1], index + 1, error.text);
            if (pending && pending->line != 0) {
                error.text = "duplicate MENU";
                pending = nullptr;
            }
            valid = pending && parseMenu(tokens, *pending, modeSource, error.text);
            if (valid) pending->line = index + 1;
        } else if ((keyword == "ITEM" && tokens.size() >= 4) ||
                   (keyword == "SUBITEM" && tokens.size() >= 5)) {
            auto* pending = menuNamed(menus, tokens[1], index + 1, error.text);
            valid = pending && parseEntry(tokens, keyword == "SUBITEM", layout, *pending,
                                          error.text);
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
            const std::size_t side = tokens[1] == "left" ? 0 : 1;
            auto& stick = side == 0 ? tuning.left : tuning.right;
            auto& mouse = profile->mouseSticks[side];
            bool seenInner = false;
            valid = once("STICK " + std::string(tokens[1])) && settings(tokens, 2, error.text,
                [&](std::string_view key, std::string_view value) {
                    if (layout && key == "speed") return integer(value, 1, 100, mouse.speed);
                    if (layout && key == "accel") return integer(value, 0, 100, mouse.accel);
                    if (layout && key == "role") {
                        static constexpr std::array<std::string_view, 5> kRoles{
                            "off", "pointer", "scroll", "wasd", "arrows"};
                        const auto found = std::find(kRoles.begin(), kRoles.end(), value);
                        if (found == kRoles.end()) return false;
                        mouse.role = static_cast<StickRole>(found - kRoles.begin());
                        return true;
                    }
                    seenInner = seenInner || key == "inner";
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
            if (valid && mouse.role != StickRole::Off && !seenInner) stick.inner = kMouseStickInner;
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

    // Entries are numbered and named once every line was read.
    profile->entryBase = profile->controls.size();
    for (auto& pending : menus) {
        error.line = pending->line != 0 ? pending->line : pending->firstUse;
        if (!buildMenu(*pending, *profile, error.text)) return nullptr;
        profile->menus.push_back(std::move(pending->menu));
    }
    for (const auto& [slot, line] : menuMaps) {
        auto& action = profile->controls[slot / kActivatorCount]
                           .bindings[slot % kActivatorCount].action;
        const auto found = std::find_if(profile->menus.begin(), profile->menus.end(),
            [&action](const Menu& menu) { return menu.id == action.runId; });
        if (found == profile->menus.end()) {
            error = {line, "undefined menu " + action.runId};
            return nullptr;
        }
        action.code = static_cast<std::uint8_t>(found - profile->menus.begin());
    }

    if (layout) {
        profile->mouseSticks[0].shape = profile->tuning.left;
        profile->mouseSticks[1].shape = profile->tuning.right;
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
