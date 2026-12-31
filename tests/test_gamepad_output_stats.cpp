#ifdef NDEBUG
#undef NDEBUG
#endif

#include "controller/GamepadOutputStats.h"

#include <cassert>
#include <sstream>

int main() {
    using namespace asb::controller;
    GamepadOutputCounters counters;
    assert(counters.snapshot().reports == 0);

    counters.record(0x02, false, 0, 0);       // lightbar only
    counters.record(0x01, true, 40, 200);     // rumble
    counters.record(0x01, true, 0, 0);        // rumble stop
    counters.record(0x02, false, 90, 10);     // motor bytes without the rumble flag
    const auto stats = counters.snapshot();
    assert(stats.reports == 4);
    assert(stats.rumbleRequests == 2);
    assert(stats.nonZeroMotorReports == 2);
    assert(stats.lastFlags == 0x02);
    assert(stats.maximumSmallMotor == 90);
    assert(stats.maximumLargeMotor == 200);

    std::ostringstream lines;
    writeGamepadOutputStats(lines, "ds4", stats);
    assert(lines.str() ==
           "ds4_output_reports=4\n"
           "ds4_rumble_reports=2\n"
           "ds4_nonzero_motor_reports=2\n"
           "ds4_last_flags=2\n"
           "ds4_max_small_motor=90\n"
           "ds4_max_large_motor=200\n");
    return 0;
}
