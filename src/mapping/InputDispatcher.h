#pragma once

#include "mapping/MappingProfile.h"

#include <atomic>
#include <condition_variable>
#include <cstdint>
#include <functional>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

namespace asb::mapping {

struct OutputEvent {
    enum class Type : std::uint8_t { Key, Mouse, Wheel };
    Type type = Type::Key;
    std::uint16_t code = 0; // key code, MouseButton or WheelDirection
    bool down = false;
};

// Sends one event to the system. Called on the dispatcher's thread only.
class InputInjector {
public:
    virtual ~InputInjector() = default;
    virtual bool send(const OutputEvent& event) noexcept = 0;
};

// Bounded queue and worker thread in front of the injector. Under overflow
// presses are dropped, releases never.
class InputDispatcher {
public:
    static constexpr std::size_t kCapacity = 256;
    // held is called before pressing and after releasing.
    using HeldHandler = std::function<void(const std::string&)>;
    using ErrorHandler = std::function<void()>;

    InputDispatcher(std::unique_ptr<InputInjector> injector, HeldHandler held, ErrorHandler error);
    // Releases whatever is held, then stops the thread.
    ~InputDispatcher();

    void submit(const OutputEvent& event);
    // Sends the current HELD line again, for a new client.
    void repeatHeld();
    // Allows one more failure report.
    void rearmErrorReport() noexcept { reportArmed_.store(true); }
    // Waits until the queue is empty and the worker idle.
    void flush();

    [[nodiscard]] std::uint64_t failures() const noexcept { return failures_.load(); }
    [[nodiscard]] std::uint64_t dropped() const noexcept { return dropped_.load(); }

private:
    void run();
    void process(const std::vector<OutputEvent>& batch);
    bool inject(const OutputEvent& event);
    void reportHeld();

    std::unique_ptr<InputInjector> injector_;
    HeldHandler held_;
    ErrorHandler error_;

    std::mutex mutex_;
    std::condition_variable wake_;
    std::condition_variable idle_;
    std::vector<OutputEvent> queue_;
    std::vector<std::uint32_t> queuedDown_; // state at the end of the queue
    bool repeat_ = false;
    bool busy_ = false;
    bool stopping_ = false;

    std::vector<OutputEvent> down_; // worker only: what the system holds
    std::atomic_bool reportArmed_{true};
    std::atomic_uint64_t failures_{0};
    std::atomic_uint64_t dropped_{0};
    std::thread thread_;
};

} // namespace asb::mapping
