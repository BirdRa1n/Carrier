// Draws the macOS app icon (the same mark as the Windows Carrier.ico: a dot and two arcs) on the
// macOS icon grid, and writes AppIcon.icns next to this script.
//   swift apps/apple/build/make-icon.swift
import AppKit

let here = URL(fileURLWithPath: CommandLine.arguments[0]).deletingLastPathComponent()

func draw(_ size: Int) -> Data {
    let s = CGFloat(size)
    let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: size, pixelsHigh: size, bitsPerSample: 8,
                               samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB,
                               bytesPerRow: 0, bitsPerPixel: 0)!
    NSGraphicsContext.saveGraphicsState()
    NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: rep)
    let ctx = NSGraphicsContext.current!.cgContext
    let u = s / 1024 // design units: 1024 canvas, 824 body, as in Apple's macOS icon template

    // Body with a soft drop shadow.
    let body = CGRect(x: 100 * u, y: 100 * u, width: 824 * u, height: 824 * u)
    let path = CGPath(roundedRect: body, cornerWidth: 185 * u, cornerHeight: 185 * u, transform: nil)
    ctx.saveGState()
    ctx.setShadow(offset: CGSize(width: 0, height: -10 * u), blur: 28 * u, color: NSColor.black.withAlphaComponent(0.3).cgColor)
    ctx.addPath(path)
    ctx.setFillColor(NSColor(srgbRed: 0, green: 0.37, blue: 0.72, alpha: 1).cgColor)
    ctx.fillPath()
    ctx.restoreGState()

    // Vertical gradient, lighter at the top.
    ctx.saveGState()
    ctx.addPath(path)
    ctx.clip()
    let colors = [NSColor(srgbRed: 0.16, green: 0.55, blue: 0.95, alpha: 1).cgColor,
                  NSColor(srgbRed: 0.0, green: 0.33, blue: 0.68, alpha: 1).cgColor] as CFArray
    let gradient = CGGradient(colorsSpace: CGColorSpace(name: CGColorSpace.sRGB), colors: colors, locations: [0, 1])!
    ctx.drawLinearGradient(gradient, start: CGPoint(x: 0, y: body.maxY), end: CGPoint(x: 0, y: body.minY), options: [])
    ctx.restoreGState()

    // The mark: dot plus two arcs opening upwards, centred on the dot.
    let centre = CGPoint(x: 512 * u, y: 380 * u)
    ctx.setFillColor(NSColor.white.cgColor)
    ctx.fillEllipse(in: CGRect(x: centre.x - 62 * u, y: centre.y - 62 * u, width: 124 * u, height: 124 * u))
    ctx.setStrokeColor(NSColor.white.cgColor)
    ctx.setLineWidth(78 * u)
    ctx.setLineCap(.butt)
    for radius: CGFloat in [200, 340] {
        ctx.addArc(center: centre, radius: radius * u, startAngle: .pi * 0.2, endAngle: .pi * 0.8, clockwise: false)
        ctx.strokePath()
    }

    NSGraphicsContext.restoreGraphicsState()
    return rep.representation(using: .png, properties: [:])!
}

let iconset = FileManager.default.temporaryDirectory.appendingPathComponent("AppIcon.iconset")
try? FileManager.default.removeItem(at: iconset)
try FileManager.default.createDirectory(at: iconset, withIntermediateDirectories: true)
for base in [16, 32, 128, 256, 512] {
    try draw(base).write(to: iconset.appendingPathComponent("icon_\(base)x\(base).png"))
    try draw(base * 2).write(to: iconset.appendingPathComponent("icon_\(base)x\(base)@2x.png"))
}
let task = Process()
task.executableURL = URL(fileURLWithPath: "/usr/bin/iconutil")
task.arguments = ["-c", "icns", iconset.path, "-o", here.appendingPathComponent("AppIcon.icns").path]
try task.run()
task.waitUntilExit()
print(task.terminationStatus == 0 ? "Wrote AppIcon.icns" : "iconutil failed")
