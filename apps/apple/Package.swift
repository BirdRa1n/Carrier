// swift-tools-version: 6.0
import PackageDescription

let package = Package(
    name: "Carrier",
    defaultLocalization: "pt",
    platforms: [.macOS(.v14), .iOS(.v17)],
    products: [
        .library(name: "CarrierCore", targets: ["CarrierCore"]),
        .library(name: "CarrierVoice", targets: ["CarrierVoice"]),
        .library(name: "CarrierTransport", targets: ["CarrierTransport"]),
        .executable(name: "Carrier", targets: ["CarrierMac"]),
    ],
    targets: [
        // Protocol, cryptography and messaging. No UI and no platform I/O, so iOS can reuse it.
        .target(name: "CarrierCore"),
        // Codec 2 1.2.0, speech codec only (LGPL-2.1, vendored by Sources/CCodec2/vendor.py).
        .target(
            name: "CCodec2",
            path: "Sources/CCodec2",
            exclude: ["vendor.py", "COPYING"],
            sources: ["src"],
            publicHeadersPath: "include",
            cSettings: [.headerSearchPath("src"), .unsafeFlags(["-w"])]
        ),
        // Voice messages: Codec 2 encode/decode of PROTOCOL.md §5.5 voice content. No platform I/O.
        .target(name: "CarrierVoice", dependencies: ["CarrierCore", "CCodec2"]),
        // USB serial (macOS only) and BLE (macOS and iOS) links to the LoRa device.
        .target(name: "CarrierTransport", dependencies: ["CarrierCore"]),
        // The macOS app (SwiftUI). Sources/CarrierShared (AppModel, storage, image and voice
        // services) is compiled into this target and into the iOS app (iOS/Carrier.xcodeproj).
        .executableTarget(
            name: "CarrierMac",
            dependencies: ["CarrierCore", "CarrierTransport", "CarrierVoice"],
            path: "Sources",
            exclude: ["CarrierCore", "CCodec2", "CarrierVoice", "CarrierTransport"],
            sources: ["CarrierMac", "CarrierShared"]
        ),
        .testTarget(name: "CarrierCoreTests", dependencies: ["CarrierCore"]),
        .testTarget(name: "CarrierVoiceTests", dependencies: ["CarrierVoice"]),
    ],
    swiftLanguageModes: [.v5]
)
