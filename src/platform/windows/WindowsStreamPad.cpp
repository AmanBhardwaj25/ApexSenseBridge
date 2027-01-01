#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <initguid.h>
#include <cfgmgr32.h>
#include <devpkey.h>
#include <setupapi.h>

#include "platform/StreamPad.h"

#include <array>

namespace asb::platform {
namespace {

DEFINE_GUID(kXusbInterface, 0xEC87F1E3, 0xC13B, 0x4100, 0xB5, 0xF7, 0x8B, 0x84, 0xD5, 0x42,
            0x60, 0xCB);

std::wstring property(DEVINST device, const DEVPROPKEY& key) {
    wchar_t text[512]{};
    DEVPROPTYPE type = 0;
    ULONG size = sizeof(text) - sizeof(wchar_t);
    if (CM_Get_DevNode_PropertyW(device, &key, &type, reinterpret_cast<PBYTE>(text), &size, 0) !=
        CR_SUCCESS) {
        return {};
    }
    return text;
}

class XusbPad final : public StreamPad {
public:
    explicit XusbPad(HANDLE handle) : handle_(handle) {}
    ~XusbPad() override {
        if (rumbling_) rumble(0, 0);
        CloseHandle(handle_);
    }

    bool read(XInputSnapshot& pad) override {
        auto request = xusb::stateRequest();
        std::array<std::uint8_t, xusb::kStateSize> data{};
        DWORD size = 0;
        if (!DeviceIoControl(handle_, xusb::kGetState, request.data(),
                             static_cast<DWORD>(request.size()), data.data(),
                             static_cast<DWORD>(data.size()), &size, nullptr)) {
            return false;
        }
        const auto report = xusb::parseState({data.data(), size});
        if (!report) return false;
        pad = report->pad;
        return true;
    }

    bool rumble(std::uint8_t low, std::uint8_t high) override {
        auto request = xusb::rumbleRequest(low, high);
        DWORD size = 0;
        rumbling_ = low != 0 || high != 0;
        return DeviceIoControl(handle_, xusb::kSetState, request.data(),
                               static_cast<DWORD>(request.size()), nullptr, 0, &size, nullptr) != 0;
    }

private:
    HANDLE handle_;
    bool rumbling_ = false;
};

} // namespace

namespace {

// The node itself first, then its descendants. Xbox pads are two deep.
void appendSubtree(DEVINST node, int depth, std::vector<std::wstring>& ids) {
    ids.push_back(property(node, DEVPKEY_Device_InstanceId));
    DEVINST child = 0;
    if (depth >= 4 || CM_Get_Child(&child, node, 0) != CR_SUCCESS) return;
    do {
        appendSubtree(child, depth + 1, ids);
    } while (CM_Get_Sibling(&child, child, 0) == CR_SUCCESS);
}

} // namespace

std::vector<XusbDevice> listXusbDevices() {
    std::vector<XusbDevice> result;
    const HDEVINFO set = SetupDiGetClassDevsW(&kXusbInterface, nullptr, nullptr,
                                              DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
    if (set == INVALID_HANDLE_VALUE) return result;
    SP_DEVICE_INTERFACE_DATA interfaceData{sizeof(interfaceData)};
    for (DWORD i = 0; SetupDiEnumDeviceInterfaces(set, nullptr, &kXusbInterface, i, &interfaceData);
         ++i) {
        DWORD size = 0;
        SetupDiGetDeviceInterfaceDetailW(set, &interfaceData, nullptr, 0, &size, nullptr);
        if (size < sizeof(SP_DEVICE_INTERFACE_DETAIL_DATA_W)) continue;
        std::vector<std::uint8_t> buffer(size);
        auto* detail = reinterpret_cast<SP_DEVICE_INTERFACE_DETAIL_DATA_W*>(buffer.data());
        detail->cbSize = sizeof(*detail);
        SP_DEVINFO_DATA info{sizeof(info)};
        if (!SetupDiGetDeviceInterfaceDetailW(set, &interfaceData, detail, size, nullptr, &info)) {
            continue;
        }
        XusbDevice device{detail->DevicePath, {}, {}};
        appendSubtree(info.DevInst, 0, device.subtree);
        DEVINST node = info.DevInst;
        for (int depth = 0; depth < 8; ++depth) {
            device.chain.push_back({property(node, DEVPKEY_Device_InstanceId),
                                    property(node, DEVPKEY_Device_Service)});
            if (CM_Get_Parent(&node, node, 0) != CR_SUCCESS) break;
        }
        result.push_back(std::move(device));
    }
    SetupDiDestroyDeviceInfoList(set);
    return result;
}

std::unique_ptr<StreamPad> openXusbPad(const std::wstring& path) {
    const HANDLE handle = CreateFileW(path.c_str(), GENERIC_READ | GENERIC_WRITE,
                                      FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING,
                                      FILE_ATTRIBUTE_NORMAL, nullptr);
    if (handle == INVALID_HANDLE_VALUE) return nullptr;
    return std::make_unique<XusbPad>(handle);
}


} // namespace asb::platform
