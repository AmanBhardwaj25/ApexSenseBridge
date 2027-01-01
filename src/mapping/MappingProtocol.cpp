#include "mapping/MappingProtocol.h"

#include "mapping/VirtualHidInjector.h"

#include <algorithm>
#include <charconv>

namespace asb::mapping {
namespace {

bool parseRevision(std::string_view text, std::uint32_t& revision) {
    const auto* end = text.data() + text.size();
    const auto result = std::from_chars(text.data(), end, revision);
    return !text.empty() && result.ec == std::errc{} && result.ptr == end;
}

// A scan code in hex, of a key a USB keyboard has.
bool parseKey(std::string_view text, std::uint16_t& key) {
    const auto* end = text.data() + text.size();
    const auto result = std::from_chars(text.data(), end, key, 16);
    if (text.empty() || result.ec != std::errc{} || result.ptr != end) return false;
    if ((key & 0xFF00) != 0 && (key & 0xFF00) != 0xE000) return false;
    return hidKey(scanStroke(key)).has_value();
}

} // namespace

void ProtocolReader::feed(std::string_view bytes) {
    for (const char c : bytes) {
        if (c != '\n') {
            // One spare byte so that a CR before the LF still fits.
            if (buffer_.size() <= kMaximumLineBytes) buffer_.push_back(c);
            else overflow_ = true;
            continue;
        }
        if (!buffer_.empty() && buffer_.back() == '\r') buffer_.pop_back();
        line(buffer_, overflow_ || buffer_.size() > kMaximumLineBytes);
        buffer_.clear();
        overflow_ = false;
    }
}

void ProtocolReader::reset() {
    buffer_.clear();
    profileLines_.clear();
    overflow_ = greeted_ = inProfile_ = inLayout_ = false;
    badLine_ = 0;
}

void ProtocolReader::send(ClientCommand::Type type) {
    ClientCommand command;
    command.type = type;
    sink_(std::move(command));
}

void ProtocolReader::reply(std::string text, bool profileError) {
    ClientCommand command;
    command.reply = std::move(text);
    command.profileError = profileError;
    sink_(std::move(command));
}

void ProtocolReader::line(std::string_view text, bool tooLong) {
    // The emergency stop works wherever it arrives.
    if (!tooLong && text == "STOP") {
        send(ClientCommand::Type::Stop);
        return;
    }
    const bool beginProfile = !tooLong && text.starts_with("PROFILE BEGIN ");
    const bool beginLayout = !tooLong && text.starts_with("LAYOUT BEGIN ");
    const bool begin = beginProfile || beginLayout;
    if (inProfile_ && !begin) {
        const std::string end = std::string(blockName()) + " END";
        if (!tooLong && (text == end || text.starts_with(end + ' '))) {
            std::uint32_t endRevision = 0;
            const bool parsed = text.size() > end.size() + 1 &&
                                parseRevision(text.substr(end.size() + 1), endRevision);
            if (!parsed || endRevision != revision_) {
                reply(std::string(blockName()) + " ERROR " + std::to_string(revision_) + ' ' +
                          std::to_string(profileLines_.size() + 1) +
                          " END does not match BEGIN", true);
                inProfile_ = false;
                return;
            }
            finishProfile();
            return;
        }
        if (badLine_ != 0) return;
        if (profileLines_.size() >= kMaximumProfileLines) {
            badLine_ = profileLines_.size() + 1;
            badText_ = "the profile has too many lines";
        } else if (tooLong) {
            badLine_ = profileLines_.size() + 1;
            badText_ = "the line is too long";
        } else {
            profileLines_.emplace_back(text);
        }
        return;
    }
    if (tooLong) {
        reply("ERROR the line is too long");
        return;
    }
    if (text.starts_with("HELLO ")) {
        if (text != "HELLO 1") {
            reply("ERROR unsupported protocol version");
            return;
        }
        greeted_ = true;
        send(ClientCommand::Type::Hello);
        return;
    }
    if (!greeted_) {
        reply("ERROR HELLO 1 must come first");
        return;
    }
    if (begin) {
        std::uint32_t revision = 0;
        if (!parseRevision(text.substr(beginLayout ? 13 : 14), revision)) {
            reply(beginLayout ? "ERROR invalid layout revision" : "ERROR invalid profile revision");
            return;
        }
        if (inProfile_) {
            reply(std::string(blockName()) + " ERROR " + std::to_string(revision_) + ' ' +
                      std::to_string(profileLines_.size() + 1) +
                      (inLayout_ ? " the layout was not ended" : " the profile was not ended"),
                  true);
        }
        inProfile_ = true;
        inLayout_ = beginLayout;
        revision_ = revision;
        profileLines_.clear();
        badLine_ = 0;
        return;
    }
    if (text == "CLEAR") send(ClientCommand::Type::Clear);
    else if (text == "INPUT ON") send(ClientCommand::Type::InputOn);
    else if (text == "INPUT OFF") send(ClientCommand::Type::InputOff);
    else if (text == "OVERLAY ON") send(ClientCommand::Type::OverlayOn);
    else if (text == "OVERLAY OFF") send(ClientCommand::Type::OverlayOff);
    else if (text == "CAPTURE ON") send(ClientCommand::Type::CaptureOn);
    else if (text == "CAPTURE OFF") send(ClientCommand::Type::CaptureOff);
    else if (text == "RESUME") send(ClientCommand::Type::Resume);
    else if (text == "LAYOUT") send(ClientCommand::Type::LayoutClear);
    else if (text == "MOUSE ON") send(ClientCommand::Type::MouseOn);
    else if (text == "MOUSE OFF") send(ClientCommand::Type::MouseOff);
    else if (text.starts_with("KEY DOWN ") || text.starts_with("KEY UP ")) {
        ClientCommand command;
        const bool down = text[4] == 'D';
        command.type = down ? ClientCommand::Type::KeyDown : ClientCommand::Type::KeyUp;
        if (!parseKey(text.substr(down ? 9 : 7), command.key)) {
            reply("ERROR not a keyboard key");
            return;
        }
        sink_(std::move(command));
    }
    else reply("ERROR unknown command");
}

void ProtocolReader::finishProfile() {
    inProfile_ = false;
    ParseError error;
    auto profile = parseProfile(profileLines_, revision_, modeSource_, error, inLayout_);
    // The kept lines come before the one that was rejected on arrival.
    if (profile && badLine_ != 0) {
        profile = nullptr;
        error = {badLine_, badText_};
    }
    profileLines_.clear();
    if (!profile) {
        reply(std::string(blockName()) + " ERROR " + std::to_string(revision_) + ' ' +
                  std::to_string(error.line) + ' ' + error.text, true);
        return;
    }
    ClientCommand command;
    command.type = inLayout_ ? ClientCommand::Type::Layout : ClientCommand::Type::Profile;
    command.profile = std::move(profile);
    sink_(std::move(command));
}

void CommandInbox::push(ClientCommand command) {
    std::unique_lock lock(mutex_);
    room_.wait(lock, [this] { return closed_ || commands_.size() < kCapacity; });
    if (closed_) return;
    commands_.push_back(std::move(command));
    pending_.store(true, std::memory_order_release);
}

bool CommandInbox::tryDrain(std::vector<ClientCommand>& out) {
    out.clear();
    if (!pending_.load(std::memory_order_acquire)) return false;
    std::unique_lock lock(mutex_, std::try_to_lock);
    if (!lock) return false;
    out.swap(commands_);
    pending_.store(false, std::memory_order_release);
    lock.unlock();
    room_.notify_all();
    return !out.empty();
}

void CommandInbox::close() {
    {
        std::lock_guard lock(mutex_);
        closed_ = true;
    }
    room_.notify_all();
}

void OutgoingQueue::setConnected(bool connected) {
    {
        std::lock_guard lock(mutex_);
        connected_ = connected;
        entries_.clear();
        writtenTicket_ = nextTicket_ - 1;
    }
    written_.notify_all();
}

void OutgoingQueue::setWake(std::function<void()> wake) {
    std::lock_guard lock(mutex_);
    wake_ = std::move(wake);
}

std::uint64_t OutgoingQueue::push(std::string line, Kind kind) {
    std::lock_guard lock(mutex_);
    if (!connected_) return 0;
    if (entries_.size() >= kCapacity) {
        if (kind == Kind::Input) return 0;
        // Only the latest capture or mouse state matters to a client this far behind.
        if (kind == Kind::Capture || kind == Kind::Mouse) {
            std::erase_if(entries_, [kind](const Entry& entry) { return entry.kind == kind; });
        }
        const auto input = std::find_if(entries_.begin(), entries_.end(),
            [](const Entry& entry) { return entry.kind == Kind::Input; });
        if (input != entries_.end()) entries_.erase(input);
        else if (kind == Kind::Other) return 0;
    }
    const auto ticket = nextTicket_++;
    entries_.push_back({std::move(line), kind, ticket});
    if (wake_) wake_();
    return ticket;
}

bool OutgoingQueue::pop(std::string& line, std::uint64_t& ticket) {
    std::lock_guard lock(mutex_);
    if (entries_.empty()) return false;
    line = std::move(entries_.front().line);
    ticket = entries_.front().ticket;
    entries_.pop_front();
    return true;
}

void OutgoingQueue::markWritten(std::uint64_t ticket) {
    {
        std::lock_guard lock(mutex_);
        writtenTicket_ = std::max(writtenTicket_, ticket);
    }
    written_.notify_all();
}

void OutgoingQueue::waitWritten(std::uint64_t ticket, std::chrono::milliseconds timeout) {
    std::unique_lock lock(mutex_);
    written_.wait_for(lock, timeout, [&] { return !connected_ || writtenTicket_ >= ticket; });
}

} // namespace asb::mapping
