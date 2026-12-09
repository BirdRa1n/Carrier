// swift-tools-version: 6.0
import PackageDescription

let package = Package(
    name: "Carrier",
    defaultLocalization: "pt",
    platforms: [.macOS(.v14), .iOS(.v17)],
    products: [
        .library(name: "CarrierCore", targets: ["CarrierCore"]),
        .executable(name: "Carrier", targets: ["CarrierMac"]),
    ],
    targets: [
        // Protocol, cryptography and messaging. No UI and no platform I/O, so iOS can reuse it.
        .target(name: "CarrierCore"),
        // USB serial (macOS) and BLE links to the LoRa device.
        .target(name: "CarrierTransport", dependencies: ["CarrierCore"]),
        // The macOS app (SwiftUI).
        .executableTarget(
            name: "CarrierMac",
            dependencies: ["CarrierCore", "CarrierTransport"],
            path: "Sources/CarrierMac"
        ),
        .testTarget(name: "CarrierCoreTests", dependencies: ["CarrierCore"]),
    ],
    swiftLanguageModes: [.v5]
)
