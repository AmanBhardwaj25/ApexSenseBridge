// ApexSenseBridgeCheck.exe: what a program that HidHide does not allow can still
// get at. It is a program of its own because the bridge is on the allow list.
// Arguments: the instance ids that should be hidden, the XUSB node first.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <initguid.h>
#include <devguid.h>
#include <hidclass.h>
#include <setupapi.h>
#include <xinput.h>

#include <algorithm>
#include <cstdio>
#include <cwctype>
#include <string>
#include <vector>

namespace {

DEFINE_GUID(kXusbInterface, 0xEC87F1E3, 0xC13B, 0x4100, 0xB5, 0xF7, 0x8B, 0x84, 0xD5, 0x42,
            0x60, 0xCB);

std::wstring upper(std::wstring text) {
    std::transform(text.begin(), text.end(), text.begin(),
                   [](wchar_t c) { return static_cast<wchar_t>(std::towupper(c)); });
    return text;
}

bool wanted(const std::vector<std::wstring>& ids, const std::wstring& id) {
    return std::find(ids.begin(), ids.end(), upper(id)) != ids.end();
}

struct Found {
    unsigned present = 0;
    unsigned matched = 0;
    unsigned opened = 0;
    unsigned denied = 0;
};

// Tries to open every present interface of the class that belongs to the pad.
Found openInterfaces(const GUID& guid, const std::vector<std::wstring>& ids) {
    Found found;
    const HDEVINFO set = SetupDiGetClassDevsW(&guid, nullptr, nullptr,
                                              DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
    if (set == INVALID_HANDLE_VALUE) return found;
    SP_DEVICE_INTERFACE_DATA interfaceData{sizeof(interfaceData)};
    for (DWORD i = 0; SetupDiEnumDeviceInterfaces(set, nullptr, &guid, i, &interfaceData); ++i) {
        ++found.present;
        DWORD size = 0;
        SetupDiGetDeviceInterfaceDetailW(set, &interfaceData, nullptr, 0, &size, nullptr);
        if (size < sizeof(SP_DEVICE_INTERFACE_DETAIL_DATA_W)) continue;
        std::vector<BYTE> buffer(size);
        auto* detail = reinterpret_cast<SP_DEVICE_INTERFACE_DETAIL_DATA_W*>(buffer.data());
        detail->cbSize = sizeof(*detail);
        SP_DEVINFO_DATA info{sizeof(info)};
        wchar_t id[512]{};
        if (!SetupDiGetDeviceInterfaceDetailW(set, &interfaceData, detail, size, nullptr, &info) ||
            !SetupDiGetDeviceInstanceIdW(set, &info, id, 511, nullptr) || !wanted(ids, id)) {
            continue;
        }
        ++found.matched;
        const HANDLE handle = CreateFileW(detail->DevicePath, GENERIC_READ,
                                          FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr,
                                          OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (handle != INVALID_HANDLE_VALUE) {
            ++found.opened;
            CloseHandle(handle);
        } else if (GetLastError() == ERROR_ACCESS_DENIED) {
            ++found.denied;
        } else {
            std::printf("note=Opening a device of the pad failed with Windows error %lu.\n",
                        GetLastError());
        }
    }
    SetupDiDestroyDeviceInfoList(set);
    return found;
}

const char* verdict(const Found& found) {
    if (found.opened != 0) return "visible";
    // Listing is not blocked by HidHide: a device that is not listed was not checked.
    return found.matched != 0 && found.denied == found.matched ? "hidden" : "unknown";
}

// "\\?\HID#VID_045E&PID_028E&IG_00#3&...#{guid}" to "HID\VID_045E&PID_028E&IG_00\3&...".
std::wstring instanceFromPath(std::wstring path) {
    if (path.size() > 4 && path[0] == L'\\') path.erase(0, 4);
    const auto guid = path.rfind(L"#{");
    if (guid != std::wstring::npos) path.resize(guid);
    std::replace(path.begin(), path.end(), L'#', L'\\');
    return path;
}

const char* rawInput(const std::vector<std::wstring>& ids) {
    UINT count = 0;
    if (GetRawInputDeviceList(nullptr, &count, sizeof(RAWINPUTDEVICELIST)) != 0) return "unknown";
    std::vector<RAWINPUTDEVICELIST> devices(count + 8);
    count = static_cast<UINT>(devices.size());
    const UINT listed = GetRawInputDeviceList(devices.data(), &count, sizeof(RAWINPUTDEVICELIST));
    if (listed == static_cast<UINT>(-1)) return "unknown";
    for (UINT i = 0; i < listed; ++i) {
        wchar_t name[1024]{};
        UINT size = 1023;
        if (GetRawInputDeviceInfoW(devices[i].hDevice, RIDI_DEVICENAME, name, &size) ==
            static_cast<UINT>(-1)) continue;
        if (wanted(ids, instanceFromPath(name))) return "visible";
    }
    return "hidden";
}

} // namespace

int wmain(int argc, wchar_t** argv) {
    std::vector<std::wstring> ids;
    for (int i = 1; i < argc; ++i) ids.push_back(upper(argv[i]));
    if (ids.empty()) return 1;

    const auto xusb = openInterfaces(kXusbInterface, ids);
    unsigned slots = 0;
    for (DWORD slot = 0; slot < XUSER_MAX_COUNT; ++slot) {
        XINPUT_STATE state{};
        if (XInputGetState(slot, &state) == ERROR_SUCCESS) ++slots;
    }
    std::printf("xinput=%s\n", verdict(xusb));
    std::printf("note=XInput reports %u pad(s); Windows has %u XInput device(s).\n", slots,
                xusb.present);

    GUID hidGuid = GUID_DEVINTERFACE_HID;
    const auto hid = openInterfaces(hidGuid, ids);
    std::printf("hid=%s\n", verdict(hid));
    std::printf("rawinput=%s\n", rawInput(ids));
    return 0;
}
