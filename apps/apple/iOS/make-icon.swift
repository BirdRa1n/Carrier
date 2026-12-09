// Draws the iOS app icon (the same mark as the macOS and Windows icons: a dot and two arcs) as a
// full-bleed 1024 × 1024 PNG; iOS applies the rounded mask itself.
//   swift apps/apple/iOS/make-icon.swift
import AppKit

let here = URL(fileURLWithPath: CommandLine.arguments[0]).deletingLastPathComponent()
let size = 1024
let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: size, pixelsHigh: size, bitsPerSample: 8,
                           samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB,
                           bytesPerRow: 0, bitsPerPixel: 0)!
NSGraphicsContext.saveGraphicsState()
NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: rep)
let ctx = NSGraphicsContext.current!.cgContext
let s = CGFloat(size)

// Vertical gradient, lighter at the top (the App Store icon must be opaque).
let colors = [NSColor(srgbRed: 0.16, green: 0.55, blue: 0.95, alpha: 1).cgColor,
              NSColor(srgbRed: 0.0, green: 0.33, blue: 0.68, alpha: 1).cgColor] as CFArray
let gradient = CGGradient(colorsSpace: CGColorSpace(name: CGColorSpace.sRGB), colors: colors, locations: [0, 1])!
ctx.drawLinearGradient(gradient, start: CGPoint(x: 0, y: s), end: CGPoint(x: 0, y: 0), options: [])

// The mark, a little smaller than on macOS so it sits inside the iOS mask comfortably.
let u = s / 975
let centre = CGPoint(x: 512, y: 512 - 145)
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

let out = here.appendingPathComponent("Carrier/Assets.xcassets/AppIcon.appiconset/AppIcon.png")
try rep.representation(using: .png, properties: [:])!.write(to: out)
print("Wrote \(out.path)")
