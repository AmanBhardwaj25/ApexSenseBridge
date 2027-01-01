#include "stream/StreamOptions.h"

#include "platform/SessionControl.h"

namespace asb::stream {

namespace rear = platform::rear;

bool parseStreamOptions(const std::vector<std::wstring>& arguments, StreamOptions& options,
                        std::string& error) {
    StreamOptions parsed;
    for (std::size_t i = 0; i < arguments.size(); ++i) {
        const auto& name = arguments[i];
        if (name == L"--mapping-send-input") {
            parsed.mappingSendInput = true;
            continue;
        }
        if (i + 1 >= arguments.size()) {
            error = "An option of bridge-stream is unknown or has no value.";
            return false;
        }
        const auto& wide = arguments[++i];
        std::string value;
        for (const auto c : wide) value += c < 128 ? static_cast<char>(c) : '?';
        bool valid = true;
        if (name == L"--pad") {
            parsed.session.pad = wide;
        } else if (name == L"--controller-type") {
            const auto type = controller::parseControllerType(value);
            valid = type.has_value();
            if (type) parsed.session.type = streamType(*type);
        } else if (name == L"--vibration-strength") {
            valid = !value.empty() && value.size() <= 3 &&
                    value.find_first_not_of("0123456789") == std::string::npos;
            if (valid) parsed.session.vibrationPercent = static_cast<unsigned>(std::stoul(value));
        } else if (name == L"--rear-map") {
            valid = rear::parseRearMap(value, parsed.session.rearBindings);
        } else if (name == L"--mode-button") {
            for (std::size_t button = 0; button < 4; ++button) {
                if (rear::equalsIgnoreCase(value, rear::kRearButtonNames[button])) {
                    parsed.session.modeButton = button;
                }
            }
            valid = parsed.session.modeButton.has_value();
        } else if (name == L"--session-token") {
            valid = platform::isValidSessionToken(value);
            parsed.sessionToken = value;
        } else if (name == L"--session-owner-pid") {
            valid = !value.empty() && value.size() <= 10 &&
                    value.find_first_not_of("0123456789") == std::string::npos;
            if (valid) {
                parsed.ownerProcessId = static_cast<std::uint32_t>(std::stoull(value));
            }
        } else if (name == L"--viiper") {
            parsed.viiper = wide;
        } else {
            valid = false;
        }
        if (!valid) {
            error = "bridge-stream does not accept that value or option.";
            return false;
        }
    }
    if (parsed.session.pad.empty()) {
        error = "bridge-stream needs --pad.";
        return false;
    }
    if (parsed.ownerProcessId && !parsed.sessionToken) {
        error = "--session-owner-pid requires --session-token.";
        return false;
    }
    options = std::move(parsed);
    return true;
}

} // namespace asb::stream
