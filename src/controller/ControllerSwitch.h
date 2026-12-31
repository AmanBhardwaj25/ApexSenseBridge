#pragma once

#include "controller/ControllerType.h"

#include <chrono>
#include <functional>
#include <future>
#include <optional>
#include <string>
#include <utility>

namespace asb::controller {

enum class SwitchOutcome {
    Switched,
    // The new type failed and the previous one is back.
    Reverted,
    // No usable controller, or one could not be confirmed gone.
    Failed,
    Cancelled,
};

struct SwitchReport {
    SwitchOutcome outcome = SwitchOutcome::Failed;
    // Valid for Switched and Reverted.
    ControllerType active = ControllerType::DualSense;
    std::string message;
};

struct SwitchHooks {
    // Removes the device of this type and confirms that Windows no longer has
    // it. Must also succeed after a failed or partial create.
    std::function<bool(ControllerType, std::string&)> remove;
    // Creates the device and waits until it is ready.
    std::function<bool(ControllerType, std::string&)> create;
    std::function<bool()> stopRequested;
};

// Never creates a device before the previous one is confirmed gone.
[[nodiscard]] inline SwitchReport performControllerSwitch(
    ControllerType from, ControllerType to, const SwitchHooks& hooks) {
    const auto stopped = [&hooks] { return hooks.stopRequested && hooks.stopRequested(); };
    std::string error;
    const auto failed = [&](std::string message) {
        return SwitchReport{stopped() ? SwitchOutcome::Cancelled : SwitchOutcome::Failed, from,
                            std::move(message)};
    };
    if (!hooks.remove(from, error)) return failed(error);
    if (stopped()) return {SwitchOutcome::Cancelled, from, {}};
    if (hooks.create(to, error)) return {SwitchOutcome::Switched, to, {}};
    const std::string createError = error;
    if (!hooks.remove(to, error)) return failed(createError + "; " + error);
    if (stopped()) return {SwitchOutcome::Cancelled, from, createError};
    if (hooks.create(from, error)) return {SwitchOutcome::Reverted, from, createError};
    const std::string restoreError = error;
    (void)hooks.remove(from, error);
    return failed(createError + "; restoring the previous controller failed: " + restoreError);
}

// Runs one switch at a time on a worker thread so that input keeps being read.
// Requests made meanwhile coalesce into the last one. All members are called
// from the engine loop thread; only the hooks run on the worker.
class ControllerSwitcher {
public:
    ControllerSwitcher(ControllerType initial, SwitchHooks hooks,
                       std::function<void()> neutralize)
        : hooks_(std::move(hooks)), neutralize_(std::move(neutralize)), current_(initial) {}

    void request(ControllerType type) noexcept { pending_ = type; }

    // Returns the report of a finished switch; otherwise starts a pending one.
    [[nodiscard]] std::optional<SwitchReport> tick() {
        if (worker_.valid()) {
            if (worker_.wait_for(std::chrono::seconds(0)) != std::future_status::ready) {
                return std::nullopt;
            }
            return collect();
        }
        if (!pending_) return std::nullopt;
        const auto target = *pending_;
        pending_.reset();
        if (target == current_ || ended_) return std::nullopt;
        neutralize_();
        worker_ = std::async(std::launch::async, [this, from = current_, target] {
            return performControllerSwitch(from, target, hooks_);
        });
        return std::nullopt;
    }

    // Drops pending requests and waits for a running switch.
    [[nodiscard]] std::optional<SwitchReport> finish() {
        pending_.reset();
        if (!worker_.valid()) return std::nullopt;
        return collect();
    }

    [[nodiscard]] bool busy() const noexcept { return worker_.valid(); }
    // A request for another type that tick() has not started yet.
    [[nodiscard]] bool changePending() const noexcept {
        return pending_ && *pending_ != current_;
    }
    // The type in use. While busy this is still the type being replaced.
    [[nodiscard]] ControllerType current() const noexcept { return current_; }

private:
    SwitchReport collect() {
        auto report = worker_.get();
        if (report.outcome == SwitchOutcome::Switched ||
            report.outcome == SwitchOutcome::Reverted) {
            current_ = report.active;
        } else {
            ended_ = true;
        }
        return report;
    }

    SwitchHooks hooks_;
    std::function<void()> neutralize_;
    ControllerType current_;
    std::optional<ControllerType> pending_;
    bool ended_ = false;
    // Last, so that a running worker is joined before the hooks go away.
    std::future<SwitchReport> worker_;
};

} // namespace asb::controller
