#include "mapping_test_support.h"

#include "mapping/KeyStroke.h"
#include "mapping/MappingProtocol.h"

#include <algorithm>

using namespace test;
using namespace asb::mapping;

namespace {

ParseError failure(const std::vector<std::string>& lines,
                   std::optional<unsigned> mode = std::nullopt) {
    ParseError error;
    const auto result = parseProfile(lines, 1, mode, error);
    if (result) std::fprintf(stderr, "accepted: %s\n", lines.back().c_str());
    assert(!result && !error.text.empty());
    return error;
}

void everyErrorKind() {
    const std::vector<std::string> bad{
        "NOPE", "MAP", "MAP Cross single", "MAP Nothing single none",
        "MAP cross single none", "MAP Cross+Cross single none", "MAP Cross+ single none",
        "MAP M1+M2+M3+M4+L1 single none", "MAP Cross tap none", "MAP Cross+L1 triple none",
        "MAP Cross single jump", "MAP Cross single pad:", "MAP Cross single pad:M1",
        "MAP Cross single key:", "MAP Cross single key:00", "MAP Cross single key:FF",
        "MAP Cross single key:100", "MAP Cross single key:G", "MAP Cross single key:01",
        "MAP Cross single key:02", "MAP Cross single key:04", "MAP Cross single key:05",
        "MAP Cross single key:06", "MAP Cross single key:07",
        "MAP Cross single key:Dn",
        "MAP Cross single pad:L1+R1+Cross", "MAP Cross single key:0En", "MAP Cross single key:n",
        "MAP Cross single key:41+41", "MAP Cross single key:41+42+43+44+45+46+47",
        "MAP Cross single mouse:side", "MAP Cross single wheel:in", "MAP Cross single run:",
        "MAP Cross single run:has.dot", "MAP Cross single run:123456789012345678901234567890123",
        "MAP Cross single none turbo=39", "MAP Cross single none turbo=2001",
        "MAP Cross single none turbo=100 turbo=100", "MAP Cross single none toggle=2",
        "MAP Cross single none hold=1", "MAP Cross start none speed=1",
        "TIMING long=0", "TIMING long=x", "TIMING fast=1", "TIMING long=1 long=2",
        "STICK middle", "STICK left inner=91", "STICK left outer=91", "STICK left anti=91",
        "STICK left sens=9", "STICK left sens=401", "STICK left rotate=181",
        "STICK left invertx=2", "STICK left inner=50 outer=46", "STICK left curve=1,2,3",
        "STICK left curve=20,20,20,40,60,60,80,80", "STICK left curve=20,40,40,30,60,60,80,80",
        "STICK left curve=20,20,40,40,60,60,80,101", "STICKSWAP",
        "STICK left curve=0,20,40,40,60,60,80,80", "TRIGGER left curve=20,20,40,40,60,60,100,80",
        "MAP Mute single none", "MAP M1+Mute single none", "MAP M1 single pad:Mute+Mute", "STICKSWAP 2",
        "TRIGGER left start=91", "TRIGGER left end=9", "TRIGGER left start=50 end=54",
        "TRIGGER left deadzone=1", "GYRO sens=24", "GYRO sens=401", "GYRO pitch=100"};
    for (const auto& line : bad) assert(failure({line}).line == 1);

    assert(failure({"MAP Cross single none", "", "MAP Cross single none"}).line == 3);
    failure({"MAP M1+M2 single none", "MAP M2+M1 single none"});
    failure({"TIMING long=200", "TIMING multi=200"});
    failure({"STICK left inner=1", "STICK left inner=1"});
    failure({"STICKSWAP 0", "STICKSWAP 1"});
    failure({"GYRO sens=100", "GYRO sens=100"});
}

void modeButtonRules() {
    constexpr unsigned kM3 = source::kM1 + 2;
    assert(profile({"MAP M3 single key:41"}, kM3));
    failure({"MAP M3 long key:41"}, kM3);
    failure({"MAP M3+Cross single key:41"}, kM3);
    assert(profile({"MAP M3+M1 single key:41"}, kM3));
    assert(profile({"MAP M3+M1 single key:41"}));
}

void limits() {
    assert(failure({std::string(kMaximumLineBytes + 1, ' ')}).line == 1);
    assert(profile({std::string(kMaximumLineBytes, ' ')}));
    std::vector<std::string> many(kMaximumProfileLines, "");
    assert(profile(many));
    many.emplace_back();
    assert(failure(many).line == kMaximumProfileLines + 1);
}

void acceptedProfile() {
    const auto parsed = profile({
        "TIMING long=400 multi=200 shortcut=80",
        "MAP M1 single key:11+10+1B",
        "MAP M2 double mouse:x2 turbo=100 toggle=1",
        "MAP M1+M2 release wheel:left",
        "MAP Cross long run:open_app-1",
        "MAP Triangle start pad:L1+R1 hold=1",
        "STICK left inner=10 outer=5 anti=3 sens=150 curve=1,10,30,30,60,70,99,100 invertx=1 inverty=1 rotate=-180",
        "STICK right",
        "STICKSWAP 1",
        "TRIGGER right start=10 end=90",
        "GYRO sens=200"});
    assert(parsed->revision == 7);
    assert(parsed->timing.longMs == 400 && parsed->timing.multiMs == 200);
    assert(parsed->timing.shortcutMs == 80);
    assert(parsed->controls.size() == kSourceCount + 1);
    assert(parsed->shortcutMembers == mask({"M1", "M2"}));
    assert(parsed->managed == mask({"M1", "M2", "Cross", "Triangle"}));
    // Cross keeps its function; Triangle's start replaces it; M2 has none.
    assert(parsed->controls[0].binding(Activator::Single).implicit);
    assert(!parsed->controls[3].has(Activator::Single));
    assert(!parsed->controls[source::kM1 + 1].has(Activator::Single));
    assert(parsed->tuning.swapSticks && parsed->tuning.gyroSensitivity == 200);
    assert(parsed->tuning.left.rotate == -180 && parsed->tuning.right == StickSettings{});
    assert(parsed->tuning.rightTrigger.end == 90);
    assert(profile({})->managed == 0);
}

void everyKeyboardKey() {
    for (int vk = 1; vk <= 0xFE; ++vk) {
        if (vk == 1 || vk == 2 || (vk >= 4 && vk <= 7)) continue;
        char line[40];
        std::snprintf(line, sizeof(line), "MAP M1 single key:%02X", vk);
        assert(profile({line})->controls[source::kM1].bindings[0].action.keys[0] == vk);
    }
    const auto both = profile({"MAP M1 single key:0D+0Dn"});
    const auto& action = both->controls[source::kM1].bindings[0].action;
    assert(action.keyCount == 2 && action.keys[0] == 0x0D && action.keys[1] == kNumpadEnter);
    failure({"MAP M1 single key:0Dn+0Dn"});
}

void scanCodes() {
    const auto check = [](std::uint16_t code, std::uint32_t mapped, std::uint16_t scan,
                          bool extended) {
        const auto stroke = keyStroke(code, mapped);
        assert(stroke.useScan && stroke.scan == scan && stroke.extended == extended);
    };
    check(0x0D, 0x1C, 0x1C, false);
    check(kNumpadEnter, 0x1C, 0x1C, true);
    // Arrows and the navigation block share scan codes with the number pad.
    for (const auto [vk, scan] : std::initializer_list<std::pair<int, int>>{
             {0x25, 0x4B}, {0x26, 0x48}, {0x27, 0x4D}, {0x28, 0x50}, {0x2D, 0x52},
             {0x2E, 0x53}, {0x24, 0x47}, {0x23, 0x4F}, {0x21, 0x49}, {0x22, 0x51}}) {
        check(static_cast<std::uint16_t>(vk), scan, static_cast<std::uint16_t>(scan), true);
    }
    check(0x68, 0x48, 0x48, false);      // number pad 8
    check(0x6F, 0xE035, 0x35, true);     // divide
    check(0xA3, 0xE01D, 0x1D, true);     // right Ctrl
    check(0xA2, 0x1D, 0x1D, false);      // left Ctrl
    check(0xA5, 0xE038, 0x38, true);     // right Alt
    check(0xA1, 0x36, 0x36, false);      // right Shift
    check(0x5B, 0xE05B, 0x5B, true);     // left Win
    check(0x5C, 0xE05C, 0x5C, true);     // right Win
    check(0x90, 0x45, 0x45, true);       // NumLock
    check(0x2C, 0x54, 0x37, true);       // Print Screen
    check(0x7C, 0x64, 0x64, false);      // F13
    for (const int key : {0x13, 0xA6, 0xAD, 0xAE, 0xB0, 0xB3, 0xB7}) {
        const auto vk = static_cast<std::uint16_t>(key);
        const auto stroke = keyStroke(vk, 0xE11D);
        assert(!stroke.useScan && stroke.vk == vk);
    }
    assert(!keyStroke(0x87, 0).useScan);
}

struct Reader {
    std::vector<ClientCommand> commands;
    ProtocolReader reader{std::nullopt,
                          [this](ClientCommand command) { commands.push_back(std::move(command)); }};

    std::string replies() {
        std::string joined;
        for (const auto& command : commands) {
            if (command.type == ClientCommand::Type::Reply) joined += command.reply + '\n';
        }
        return joined;
    }
    std::vector<ClientCommand::Type> types() {
        std::vector<ClientCommand::Type> result;
        for (const auto& command : commands) result.push_back(command.type);
        return result;
    }
};

void protocolLines() {
    using Type = ClientCommand::Type;
    Reader before;
    before.reader.feed("CLEAR\nHELLO 2\nSTOP\n");
    assert(before.types() == std::vector<Type>({Type::Reply, Type::Reply, Type::Stop}));

    Reader r;
    for (const char c : std::string_view("HELLO 1\r\nCLEAR\nINPUT ON\nINPUT OFF\nRESUME\n")) {
        r.reader.feed(std::string_view(&c, 1));
    }
    assert(r.types() == std::vector<Type>(
        {Type::Hello, Type::Clear, Type::InputOn, Type::InputOff, Type::Resume}));

    r.commands.clear();
    r.reader.feed("PROFILE BEGIN 4294967295\nMAP M1 single key:41\nPROFILE END 4294967295\n");
    assert(r.types() == std::vector<Type>({Type::Profile}));
    assert(r.commands[0].profile->revision == 4294967295U);

    r.commands.clear();
    r.reader.feed("PROFILE BEGIN 3\nGYRO sens=100\nBAD\nPROFILE END 3\n");
    assert(r.replies().starts_with("PROFILE ERROR 3 2 "));
    assert(r.commands[0].profileError);

    r.commands.clear();
    r.reader.feed("PROFILE BEGIN 4\nPROFILE END 5\n");
    assert(r.replies().starts_with("PROFILE ERROR 4 1 "));

    r.commands.clear();
    r.reader.feed("PROFILE BEGIN 5\nGYRO sens=100\n" + std::string(3000, 'x') +
                  "\nPROFILE END 5\n");
    assert(r.replies() == "PROFILE ERROR 5 2 the line is too long\n");

    r.commands.clear();
    std::string big = "PROFILE BEGIN 6\n";
    for (std::size_t i = 0; i <= kMaximumProfileLines + 5; ++i) big += "\n";
    r.reader.feed(big + "PROFILE END 6\n");
    assert(r.replies() == "PROFILE ERROR 6 2049 the profile has too many lines\n");

    r.commands.clear();
    r.reader.feed(std::string(2000, 'x') + "\nwhat\nPROFILE BEGIN -1\n");
    assert(r.replies() == "ERROR the line is too long\nERROR unknown command\n"
                          "ERROR invalid profile revision\n");

    r.commands.clear();
    r.reader.feed("CAPTURE ON\nCAPTURE OFF\r\nCAPTURE\nCAPTURE on\n");
    assert(r.types() == std::vector<Type>(
        {Type::CaptureOn, Type::CaptureOff, Type::Reply, Type::Reply}));

    // STOP is honoured even in the middle of a profile.
    r.commands.clear();
    r.reader.feed("PROFILE BEGIN 8\nSTOP\nPROFILE END 8\n");
    assert(r.types() == std::vector<Type>({Type::Stop, Type::Profile}));

    r.commands.clear();
    r.reader.reset();
    r.reader.feed("CLEAR\n");
    assert(r.replies() == "ERROR HELLO 1 must come first\n");
    r.commands.clear();
    r.reader.feed("CAPTURE ON\n");
    assert(r.replies() == "ERROR HELLO 1 must come first\n");
}

void outgoingQueue() {
    OutgoingQueue queue;
    assert(queue.push("x", OutgoingQueue::Kind::Other) == 0);
    queue.setConnected(true);
    for (std::size_t i = 0; i < OutgoingQueue::kCapacity; ++i) {
        assert(queue.push(i == 0 ? "input" : "other",
                          i == 0 ? OutgoingQueue::Kind::Input : OutgoingQueue::Kind::Other) != 0);
    }
    assert(queue.push("input", OutgoingQueue::Kind::Input) == 0);
    assert(queue.push("held", OutgoingQueue::Kind::Held) != 0);   // displaces the INPUT line
    assert(queue.push("other", OutgoingQueue::Kind::Other) == 0);
    assert(queue.push("held", OutgoingQueue::Kind::Held) != 0);   // never dropped
    std::string line;
    std::uint64_t ticket = 0;
    std::size_t count = 0, inputs = 0;
    while (queue.pop(line, ticket)) {
        ++count;
        inputs += line == "input";
    }
    assert(count == OutgoingQueue::kCapacity + 1 && inputs == 0);

    // CAPTURE lines are never dropped, and a stalled client cannot grow them without end.
    for (std::size_t i = 0; i < OutgoingQueue::kCapacity; ++i) {
        assert(queue.push("other", OutgoingQueue::Kind::Other) != 0);
    }
    for (int i = 0; i < 1000; ++i) {
        assert(queue.push(i % 2 != 0 ? "off" : "on", OutgoingQueue::Kind::Capture) != 0);
    }
    count = 0;
    std::string latest;
    while (queue.pop(line, ticket)) {
        ++count;
        latest = line;
    }
    assert(count == OutgoingQueue::kCapacity + 1 && latest == "off");
}

} // namespace

int main() {
    quietFailures();
    everyErrorKind();
    modeButtonRules();
    limits();
    acceptedProfile();
    everyKeyboardKey();
    scanCodes();
    protocolLines();
    outgoingQueue();
}
