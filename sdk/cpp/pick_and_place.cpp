// Sample inspection program in C++ using the gRPC API. Build with CMake and vcpkg (see README in docs/).
// Start the simulation first:
//   vv serve samples/line-a/line-a.vvproj --scenario samples/line-a/external-program.scenario.json
#include <chrono>
#include <iostream>
#include <memory>
#include <stdexcept>
#include <string>

#include <grpcpp/grpcpp.h>

#include "virtualvision/v1/virtualvision.grpc.pb.h"

namespace vv = virtualvision::v1;

namespace {

const char* const kPlc = "plc1";
const char* const kCamera = "cam1";
const char* const kGantry = "gantry";
const char* const kLine = "cpp";

void Check(const grpc::Status& status, const std::string& what) {
    if (!status.ok()) {
        throw std::runtime_error(what + ": " + status.error_message());
    }
}

void WriteTag(vv::Plc::Stub& plc, const std::string& tag, double value) {
    grpc::ClientContext context;
    vv::TagValues request;
    request.set_device(kPlc);
    auto* entry = request.add_values();
    entry->set_tag(tag);
    entry->set_value(value);
    vv::Ack reply;
    Check(plc.WriteTags(&context, request, &reply), "WriteTags");
}

void WaitForTag(vv::Plc::Stub& plc, const std::string& tag, double expected) {
    grpc::ClientContext context;
    vv::TagNames request;
    request.set_device(kPlc);
    request.add_tags(tag);
    auto reader = plc.WatchTags(&context, request);
    vv::TagValues update;
    while (reader->Read(&update)) {
        for (const auto& value : update.values()) {
            if (value.tag() == tag && value.value() == expected) {
                context.TryCancel();
                return;
            }
        }
    }

    throw std::runtime_error("The simulation ended while waiting for " + tag);
}

void Move(vv::Motion::Stub& motion, const std::string& axis, double position) {
    grpc::ClientContext context;
    vv::MoveRequest request;
    request.set_device(kGantry);
    (*request.mutable_targets_mm())[axis] = position;
    request.set_velocity_mm_per_s(500);
    request.set_acceleration_mm_per_s2(3000);
    vv::MotionResult result;
    Check(motion.Move(&context, request, &result), "Move");
    if (result.outcome() != "Completed") {
        throw std::runtime_error("Move failed: " + result.outcome() + " " + result.message());
    }
}

}  // namespace

int main(int argc, char* argv[]) {
    const std::string address = argc > 1 ? argv[1] : "127.0.0.1:50051";
    const int cycles = argc > 2 ? std::stoi(argv[2]) : 20;

    grpc::ChannelArguments arguments;
    arguments.SetMaxReceiveMessageSize(256 * 1024 * 1024);
    const auto channel = grpc::CreateCustomChannel(address, grpc::InsecureChannelCredentials(), arguments);
    const auto plc = vv::Plc::NewStub(channel);
    const auto camera = vv::Camera::NewStub(channel);
    const auto motion = vv::Motion::NewStub(channel);
    const auto report = vv::Report::NewStub(channel);

    try {
        for (const char* axis : {"X", "Z"}) {
            grpc::ClientContext context;
            vv::HomeRequest request;
            request.set_device(kGantry);
            request.set_axis(axis);
            vv::MotionResult result;
            Check(motion->Home(&context, request, &result), "Home");
        }

        for (int i = 1; i <= cycles; ++i) {
            WaitForTag(*plc, "Part.Present", 1);
            {
                grpc::ClientContext context;
                vv::CycleBegin request;
                request.set_line(kLine);
                vv::CycleReply reply;
                Check(report->BeginCycle(&context, request, &reply), "BeginCycle");
            }

            vv::Frame frame;
            {
                // Always set a deadline: a dropped frame otherwise waits forever, just like on a real camera.
                grpc::ClientContext context;
                context.set_deadline(std::chrono::system_clock::now() + std::chrono::seconds(5));
                vv::GrabRequest request;
                request.set_device(kCamera);
                request.set_include_pixels(true);
                Check(camera->Grab(&context, request, &frame), "Grab");
            }

            const bool ok = frame.result() == vv::INSPECTION_OK;
            WriteTag(*plc, "Vision.Result", ok ? 1 : 2);
            Move(*motion, "X", 300);
            Move(*motion, "X", 0);
            WriteTag(*plc, "Vision.Done", 1);
            WaitForTag(*plc, "Part.Present", 0);
            WriteTag(*plc, "Vision.Done", 0);

            grpc::ClientContext context;
            vv::CycleEnd request;
            request.set_line(kLine);
            request.set_ok(ok);
            vv::CycleReply reply;
            Check(report->EndCycle(&context, request, &reply), "EndCycle");
            std::cout << "cycle " << i << ": frame " << frame.frame_number() << ", " << reply.duration_ms() << " ms\n";
        }
    } catch (const std::exception& ex) {
        std::cerr << "Error: " << ex.what() << "\n";
        return 1;
    }

    return 0;
}
