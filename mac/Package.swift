// swift-tools-version:6.0
import PackageDescription

let package = Package(
    name: "AnnotateToAgent",
    platforms: [.macOS(.v15)],
    targets: [
        .executableTarget(
            name: "AnnotateToAgent",
            path: "Sources/AnnotateToAgent",
            swiftSettings: [.swiftLanguageMode(.v5)],
            linkerSettings: [.linkedFramework("ScreenCaptureKit"), .linkedFramework("Carbon")]
        )
    ]
)
