#include "mapping/MouseLayout.h"

#include <algorithm>

namespace asb::mapping {
namespace {

constexpr std::uint32_t kBackSources = sourceBit(source::kM1) | sourceBit(source::kM1 + 1) |
                                       sourceBit(source::kM1 + 2) | sourceBit(source::kM1 + 3);

bool mapped(const Control& control) noexcept {
    return std::any_of(control.bindings.begin(), control.bindings.end(),
        [](const Binding& binding) { return binding.present && !binding.implicit; });
}

bool togglesMode(const Control& control) noexcept {
    return std::any_of(control.bindings.begin(), control.bindings.end(),
        [](const Binding& binding) {
            return binding.present && binding.action.kind == ActionKind::MouseMode;
        });
}

} // namespace

std::shared_ptr<const Profile> mouseModeProfile(const Profile& layout, const Profile* app) {
    auto result = std::make_shared<Profile>(layout);
    if (!app) return result;

    // Single buttons and shortcuts first, then the menu entries of both.
    std::vector<Control> entries(result->controls.begin() +
                                     static_cast<std::ptrdiff_t>(layout.entryBase),
                                 result->controls.end());
    result->controls.resize(layout.entryBase);
    std::vector<std::size_t> appMenus; // the app's menus that are carried over

    const auto carry = [&](Control control) {
        control.revision = app->revision;
        for (auto& binding : control.bindings) {
            if (!binding.present || binding.action.kind != ActionKind::Menu) continue;
            const std::size_t menu = binding.action.code;
            auto found = std::find(appMenus.begin(), appMenus.end(), menu);
            if (found == appMenus.end()) found = appMenus.insert(found, menu);
            binding.action.code = static_cast<std::uint8_t>(
                layout.menus.size() + static_cast<std::size_t>(found - appMenus.begin()));
        }
        return control;
    };

    for (std::size_t i = 0; i < app->entryBase; ++i) {
        const auto& from = app->controls[i];
        const bool back = (from.members & kBackSources) != 0;
        if (back ? !mapped(from) : !togglesMode(from)) continue;
        Control* to = nullptr;
        for (std::size_t c = 0; c < result->controls.size(); ++c) {
            if (result->controls[c].members == from.members) to = &result->controls[c];
        }
        if (!to) {
            result->controls.push_back(Control{from.members, {}, 0});
            to = &result->controls.back();
            result->shortcutMembers |= from.members;
        }
        result->managed |= from.members;
        if (back) {
            *to = carry(from);
            continue;
        }
        for (std::size_t a = 0; a < kActivatorCount; ++a) {
            if (from.bindings[a].present && from.bindings[a].action.kind == ActionKind::MouseMode) {
                to->bindings[a] = from.bindings[a];
            }
        }
    }
    // A double or triple tap of PS works in mouse mode too.
    const auto& ps = app->controls[source::kPS];
    auto& layoutPs = result->controls[source::kPS];
    bool layoutRuns = false;
    for (const auto& binding : layoutPs.bindings) {
        layoutRuns = layoutRuns || (binding.present && binding.action.kind == ActionKind::Run);
    }
    for (const auto activator : {Activator::Double, Activator::Triple}) {
        const auto a = static_cast<std::size_t>(activator);
        const auto& from = ps.bindings[a];
        // Menus have indices of their own profile and stay behind.
        if (!from.present || layoutPs.bindings[a].present || from.action.kind == ActionKind::Menu ||
            (from.action.kind == ActionKind::Run && layoutRuns)) {
            continue;
        }
        layoutPs.bindings[a] = from;
        if (from.action.kind == ActionKind::Run) layoutPs.revision = app->revision;
        result->managed |= sourceBit(source::kPS);
    }
    result->entryBase = result->controls.size();

    const auto entriesBefore = result->entryBase;
    result->controls.insert(result->controls.end(), entries.begin(), entries.end());
    for (auto& menu : result->menus) {
        for (auto& item : menu.items) {
            const auto move = [&](std::size_t& control) {
                control = control - layout.entryBase + entriesBefore;
            };
            if (item.sub.empty()) move(item.control);
            for (auto& control : item.sub) move(control);
        }
    }
    for (const std::size_t index : appMenus) {
        auto menu = app->menus[index];
        menu.revision = app->revision;
        const auto copy = [&](std::size_t& control) {
            auto entry = app->controls[control];
            entry.revision = app->revision;
            control = result->controls.size();
            result->controls.push_back(std::move(entry));
        };
        for (auto& item : menu.items) {
            if (item.sub.empty()) copy(item.control);
            for (auto& control : item.sub) copy(control);
        }
        result->menus.push_back(std::move(menu));
    }
    return result;
}

} // namespace asb::mapping
