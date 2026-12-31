#pragma once

#include "mapping/MappingProfile.h"

#include <memory>

namespace asb::mapping {

// The profile the engine runs in mouse and keyboard mode: the layout, with
// what the app's profile (may be null) keeps there. That is every mapping of a
// back button or a shortcut with one, its menus, and every mousemode mapping.
[[nodiscard]] std::shared_ptr<const Profile> mouseModeProfile(const Profile& layout,
                                                              const Profile* app);

} // namespace asb::mapping
