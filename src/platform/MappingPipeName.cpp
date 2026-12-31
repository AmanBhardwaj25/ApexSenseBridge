#include "platform/MappingPlatform.h"

namespace asb::platform {

std::string mappingPipeName(std::string_view token) {
    std::string name = R"(\\.\pipe\ApexSenseBridge.Mapping.)";
    for (const char c : token) {
        name.push_back(c >= 'a' && c <= 'f' ? static_cast<char>(c - 'a' + 'A') : c);
    }
    return name;
}

} // namespace asb::platform
