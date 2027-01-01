#include "mapping/InputDispatcher.h"

#include <algorithm>
#include <cstdio>

namespace asb::mapping {
namespace {

std::uint32_t identity(const OutputEvent& event) noexcept {
    return (static_cast<std::uint32_t>(event.type) << 16) | event.code;
}

bool isWheel(const OutputEvent& event) noexcept {
    return event.type == OutputEvent::Type::Wheel;
}

} // namespace

InputDispatcher::InputDispatcher(std::unique_ptr<InputInjector> injector, HeldHandler held,
                                 ErrorHandler error)
    : injector_(std::move(injector)), held_(std::move(held)), error_(std::move(error)) {
    queue_.reserve(kCapacity * 2);
    thread_ = std::thread([this] { run(); });
}

InputDispatcher::~InputDispatcher() {
    {
        std::lock_guard lock(mutex_);
        stopping_ = true;
    }
    wake_.notify_all();
    if (thread_.joinable()) thread_.join();
}

void InputDispatcher::submit(const OutputEvent& event) {
    {
        std::lock_guard lock(mutex_);
        const auto id = identity(event);
        const auto queued = std::find(queuedDown_.begin(), queuedDown_.end(), id);
        if (event.repeat) {
            // Never at the cost of a press: a repeat is only worth a short queue.
            if (queued == queuedDown_.end() || queue_.size() >= kCapacity / 2) return;
        } else if (isWheel(event) || event.down) {
            if (!isWheel(event) && queued != queuedDown_.end()) return;
            if (queue_.size() >= kCapacity) {
                ++dropped_;
                return;
            }
            if (!isWheel(event)) queuedDown_.push_back(id);
        } else {
            // The release of a dropped press has nothing to undo.
            if (queued == queuedDown_.end()) return;
            queuedDown_.erase(queued);
        }
        queue_.push_back(event);
    }
    wake_.notify_all();
}

void InputDispatcher::setMotion(const MotionInput& input) {
    bool wake = false;
    {
        std::lock_guard lock(mutex_);
        if (input == motion_) return;
        // A new direction is picked up at the next tick.
        wake = input.active() != motion_.active();
        motion_ = input;
    }
    if (wake) wake_.notify_all();
}

void InputDispatcher::move(const MotionStep& step) {
    if (step.x != 0 || step.y != 0) {
        inject({OutputEvent::Type::Move, 0, false, step.x, step.y});
    }
    if (step.wheelX != 0 || step.wheelY != 0) {
        inject({OutputEvent::Type::Scroll, 0, false, step.wheelX, step.wheelY});
    }
}

void InputDispatcher::repeatHeld() {
    {
        std::lock_guard lock(mutex_);
        repeat_ = true;
    }
    wake_.notify_all();
}

void InputDispatcher::flush() {
    std::unique_lock lock(mutex_);
    idle_.wait(lock, [this] { return queue_.empty() && !repeat_ && !busy_; });
}

void InputDispatcher::run() {
    std::vector<OutputEvent> batch;
    batch.reserve(kCapacity * 2);
    MouseMotion motion;
    MotionInput input;
    bool moving = false;
    MouseMotion::Clock::time_point tick{};
    for (;;) {
        bool repeat = false;
        {
            std::unique_lock lock(mutex_);
            busy_ = false;
            idle_.notify_all();
            const auto ready = [this] { return stopping_ || repeat_ || !queue_.empty(); };
            // Without motion the worker sleeps until there is something to do.
            if (!motion_.active() && !moving) {
                wake_.wait(lock, [this, &ready] { return ready() || motion_.active(); });
            } else if (moving) {
                wake_.wait_until(lock, tick,
                                 [this, &ready] { return ready() || !motion_.active(); });
            }
            if (stopping_ && queue_.empty()) break;
            input = motion_;
            batch.swap(queue_);
            queue_.clear();
            repeat = repeat_;
            repeat_ = false;
            busy_ = true;
        }
        process(batch);
        if (repeat) reportHeld();
        batch.clear();
        if (input.active() != moving) {
            moving = input.active();
            injector_->setFineTiming(moving);
            motion.reset();
            tick = {};
        }
        if (!moving) continue;
        const auto now = MouseMotion::Clock::now();
        if (now < tick) continue;
        move(motion.step(input, now));
        tick += kMotionTick;
        if (tick <= now) tick = now + kMotionTick;
    }
    if (moving) injector_->setFineTiming(false);
    // Nothing stays down, including a release that failed earlier.
    if (down_.empty()) return;
    for (std::size_t i = down_.size(); i-- > 0;) {
        auto event = down_[i];
        event.down = false;
        if (inject(event)) down_.erase(down_.begin() + static_cast<std::ptrdiff_t>(i));
    }
    reportHeld();
}

bool InputDispatcher::inject(const OutputEvent& event) {
    const bool sent = injector_->send(event);
    if (injector_->degraded() && degraded_ && degradedArmed_.exchange(false)) degraded_();
    if (sent) return true;
    ++failures_;
    if (reportArmed_.exchange(false) && error_) error_();
    return false;
}

// Runs of presses are announced first, runs of releases afterwards.
void InputDispatcher::process(const std::vector<OutputEvent>& batch) {
    const auto find = [this](const OutputEvent& event) {
        return std::find_if(down_.begin(), down_.end(),
            [&](const OutputEvent& other) { return identity(other) == identity(event); });
    };
    const auto pressing = [](const OutputEvent& event) { return event.down || isWheel(event); };
    std::size_t start = 0;
    while (start < batch.size()) {
        const bool press = pressing(batch[start]);
        std::size_t end = start + 1;
        while (end < batch.size() && pressing(batch[end]) == press) ++end;
        bool changed = false;
        if (press) {
            std::vector<OutputEvent> added;
            for (std::size_t i = start; i < end; ++i) {
                if (isWheel(batch[i]) || batch[i].repeat || find(batch[i]) != down_.end()) continue;
                down_.push_back(batch[i]);
                added.push_back(batch[i]);
            }
            if (std::any_of(added.begin(), added.end(), [](const OutputEvent& event) {
                    return event.type != OutputEvent::Type::TrayKey;
                })) {
                reportHeld();
            }
            for (std::size_t i = start; i < end; ++i) {
                // A repeat of a press that failed is not sent.
                if (batch[i].repeat && find(batch[i]) == down_.end()) continue;
                if (inject(batch[i])) continue;
                const bool wasAdded = std::any_of(added.begin(), added.end(),
                    [&](const OutputEvent& other) { return identity(other) == identity(batch[i]); });
                if (!wasAdded) continue;
                down_.erase(find(batch[i]));
                changed = true;
            }
        } else {
            for (std::size_t i = start; i < end; ++i) {
                // Still down if the release fails; tried again at shutdown.
                if (find(batch[i]) == down_.end() || !inject(batch[i])) continue;
                down_.erase(find(batch[i]));
                if (batch[i].type != OutputEvent::Type::TrayKey) changed = true;
            }
        }
        if (changed) reportHeld();
        start = end;
    }
}

void InputDispatcher::reportHeld() {
    if (!held_) return;
    std::string line = "HELD ";
    for (const auto& event : down_) {
        if (event.type == OutputEvent::Type::TrayKey) continue;
        if (line.size() > 5) line += ',';
        if (event.type == OutputEvent::Type::Key) {
            char code[8];
            std::snprintf(code, sizeof(code), "k:%02X", static_cast<unsigned>(event.code & 0xFF));
            line += code;
            if ((event.code & kNumpadBit) != 0) line += 'n';
        } else {
            line += "m:";
            line += kMouseNames[event.code];
        }
    }
    if (line.size() == 5) line += '-';
    held_(line);
}

} // namespace asb::mapping
