#pragma once

#include "mapping/MappingProfile.h"
#include "mapping/MouseMotion.h"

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
    // Move: x, y in pixels. Scroll: x, y in wheel units.
    // TrayKey is a key the Tray holds over the mapping channel. It is owned
    // apart from the mappings' keys and never named in HELD.
    enum class Type : std::uint8_t { Key, Mouse, Wheel, Move, Scroll, TrayKey };
    Type type = Type::Key;
    // Key code, MouseButton or WheelDirection. TrayKey: a scan code, with 0xE0
    // in the high byte for extended keys.
    std::uint16_t code = 0;
    bool down = false;
    int x = 0;
    int y = 0;
    // A held key pressed again. Dropped unless the key is still down.
    bool repeat = false;
};

// Sends one event to the system. Called on the dispatcher's thread only.
class InputInjector {
public:
    virtual ~InputInjector() = default;
    virtual bool send(const OutputEvent& event) noexcept = 0;
    // True while the pointer moves: waits of a few milliseconds must be exact.
    virtual void setFineTiming(bool) noexcept {}
    // True once output had to take a worse route than it should.
    [[nodiscard]] virtual bool degraded() const noexcept { return false; }
    // True while keys go to a keyboard Windows takes for a real one, which also
    // reaches administrator windows. Any thread.
    [[nodiscard]] virtual bool keyboardActive() noexcept { return false; }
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
    // Where the sticks push the pointer and the wheel. While that is anything,
    // the worker moves them on its own fixed tick.
    void setMotion(const MotionInput& input);
    // Called like the error handler, once per report allowed, while the injector
    // is degraded. Set before the first submit.
    void setDegradedHandler(ErrorHandler handler) { degraded_ = std::move(handler); }
    // Sends the current HELD line again, for a new client.
    void repeatHeld();
    // Allows one more failure report.
    void rearmErrorReport() noexcept {
        reportArmed_.store(true);
        degradedArmed_.store(true);
    }
    // Waits until the queue is empty and the worker idle.
    void flush();
    [[nodiscard]] bool keyboardActive() noexcept { return injector_->keyboardActive(); }

    [[nodiscard]] std::uint64_t failures() const noexcept { return failures_.load(); }
    [[nodiscard]] std::uint64_t dropped() const noexcept { return dropped_.load(); }

private:
    void run();
    void process(const std::vector<OutputEvent>& batch);
    void move(const MotionStep& step);
    bool inject(const OutputEvent& event);
    void reportHeld();

    std::unique_ptr<InputInjector> injector_;
    HeldHandler held_;
    ErrorHandler error_;
    ErrorHandler degraded_;

    std::mutex mutex_;
    std::condition_variable wake_;
    std::condition_variable idle_;
    std::vector<OutputEvent> queue_;
    std::vector<std::uint32_t> queuedDown_; // state at the end of the queue
    MotionInput motion_;
    bool repeat_ = false;
    bool busy_ = false;
    bool stopping_ = false;

    std::vector<OutputEvent> down_; // worker only: what the system holds
    std::atomic_bool reportArmed_{true};
    std::atomic_bool degradedArmed_{true};
    std::atomic_uint64_t failures_{0};
    std::atomic_uint64_t dropped_{0};
    std::thread thread_;
};

} // namespace asb::mapping
