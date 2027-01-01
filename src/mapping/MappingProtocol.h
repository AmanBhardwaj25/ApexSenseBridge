#pragma once

#include "mapping/ProfileParser.h"

#include <atomic>
#include <chrono>
#include <condition_variable>
#include <cstdint>
#include <deque>
#include <functional>
#include <mutex>
#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace asb::mapping {

struct ClientCommand {
    enum class Type { Hello, Profile, Clear, InputOn, InputOff, OverlayOn, OverlayOff, CaptureOn, CaptureOff, Layout, LayoutClear, MouseOn, MouseOff, KeyDown, KeyUp, Stop, Resume, Reply, Disconnected };
    Type type = Type::Reply;
    std::shared_ptr<const mapping::Profile> profile; // for Profile and Layout
    std::string reply; // for Reply
    bool profileError = false;
    std::uint16_t key = 0; // for KeyDown and KeyUp: a scan code
};

// Turns the bytes from one client into commands. Used by one thread only.
class ProtocolReader {
public:
    using Sink = std::function<void(ClientCommand)>;

    ProtocolReader(std::optional<unsigned> modeSource, Sink sink)
        : modeSource_(modeSource), sink_(std::move(sink)) {}

    void feed(std::string_view bytes);
    // A new client starts from nothing.
    void reset();

private:
    void line(std::string_view text, bool tooLong);
    void finishProfile();
    [[nodiscard]] const char* blockName() const noexcept { return inLayout_ ? "LAYOUT" : "PROFILE"; }
    void reply(std::string text, bool profileError = false);
    void send(ClientCommand::Type type);

    std::optional<unsigned> modeSource_;
    Sink sink_;
    std::string buffer_;
    bool overflow_ = false;
    bool greeted_ = false;
    bool inProfile_ = false; // inside a PROFILE or a LAYOUT block
    bool inLayout_ = false;
    std::uint32_t revision_ = 0;
    std::vector<std::string> profileLines_;
    std::size_t badLine_ = 0;
    std::string badText_;
};

// Commands for the input thread, which never waits for them.
class CommandInbox {
public:
    static constexpr std::size_t kCapacity = 32;

    // Waits for room; gives up once closed.
    void push(ClientCommand command);
    // Takes everything queued, or nothing when the lock is busy.
    bool tryDrain(std::vector<ClientCommand>& out);
    void close();

private:
    std::mutex mutex_;
    std::condition_variable room_;
    std::vector<ClientCommand> commands_;
    std::atomic_bool pending_{false};
    bool closed_ = false;
};

// Lines for the client. Bounded: INPUT lines go first, HELD, MENU, CAPTURE and
// MOUSE lines never.
class OutgoingQueue {
public:
    enum class Kind { Input, Held, Menu, Capture, Mouse, Other };
    static constexpr std::size_t kCapacity = 256;

    void setConnected(bool connected);
    void setWake(std::function<void()> wake);
    // Returns a ticket for waitWritten, or 0 when the line was dropped.
    std::uint64_t push(std::string line, Kind kind);
    bool pop(std::string& line, std::uint64_t& ticket);
    void markWritten(std::uint64_t ticket);
    void waitWritten(std::uint64_t ticket, std::chrono::milliseconds timeout);

private:
    struct Entry {
        std::string line;
        Kind kind;
        std::uint64_t ticket;
    };
    std::mutex mutex_;
    std::condition_variable written_;
    std::deque<Entry> entries_;
    std::function<void()> wake_;
    std::uint64_t nextTicket_ = 1;
    std::uint64_t writtenTicket_ = 0;
    bool connected_ = false;
};

} // namespace asb::mapping
