"""Crop the GPT-Image sheet and export the matching app sprite, GIF and icon."""

from pathlib import Path

from PIL import Image, ImageOps


ASSETS = Path(__file__).resolve().parents[1] / "Alana" / "Assets"
GRID = 4
FRAME_MS = 50
TRANSPARENT_INDEX = 255


def gif_frame(frame):
    rgb = frame.convert("RGB")
    indexed = rgb.quantize(colors=TRANSPARENT_INDEX, dither=Image.Dither.NONE)
    indexed.putpalette((indexed.getpalette() + [0] * 768)[:768])
    transparent = ImageOps.invert(frame.getchannel("A"))
    indexed.paste(TRANSPARENT_INDEX, mask=transparent)
    return indexed


def main():
    with Image.open(ASSETS / "whale-sheet.png") as source:
        source = source.convert("RGBA")
        cells = []
        for row in range(GRID):
            for column in range(GRID):
                cell = source.crop((
                    column * source.width // GRID,
                    row * source.height // GRID,
                    (column + 1) * source.width // GRID,
                    (row + 1) * source.height // GRID,
                ))
                alpha = cell.getchannel("A").point(lambda value: 255 if value >= 128 else 0)
                cell.putalpha(alpha)
                box = alpha.getbbox()
                if not box or box[0] == 0 or box[1] == 0 or box[2] == cell.width or box[3] == cell.height:
                    raise ValueError(f"Invalid sprite boundaries in cell {row + 1}, {column + 1}")
                cells.append((cell, box))

    # All cells use the same crop so each sprite keeps its original registration.
    padding = 4
    crop = (
        min(box[0] for _, box in cells) - padding,
        min(box[1] for _, box in cells) - padding,
        max(box[2] for _, box in cells) + padding,
        max(box[3] for _, box in cells) + padding,
    )
    frames = [cell.crop(crop) for cell, _ in cells]
    width, height = frames[0].size
    sheet = Image.new("RGBA", (width * GRID, height * GRID))
    for index, frame in enumerate(frames):
        sheet.paste(frame, (index % GRID * width, index // GRID * height))
    sheet.save(ASSETS / "whale-frames.png", optimize=True)

    gif_frames = [gif_frame(frame) for frame in frames]
    gif_frames[0].save(
        ASSETS / "whale-eating.gif", save_all=True, append_images=gif_frames[1:],
        duration=FRAME_MS, transparency=TRANSPARENT_INDEX, disposal=2, optimize=False,
    )
    with Image.open(ASSETS / "whale-eating.gif") as gif:
        if gif.n_frames != GRID * GRID:
            raise ValueError(f"Expected 16 GIF frames, got {gif.n_frames}")
        for index in range(gif.n_frames):
            gif.seek(index)
            if gif.info["duration"] != FRAME_MS or gif.convert("RGBA").getpixel((0, 0))[3] != 0:
                raise ValueError(f"Invalid frame timing or transparency at frame {index + 1}")

    icon = ImageOps.pad(frames[0], (256, 256), method=Image.Resampling.NEAREST)
    icon.save(ASSETS / "whale.ico")
    print(f"Validated {len(frames)} frames ({width} × {height}) at {FRAME_MS} ms each")


if __name__ == "__main__":
    main()
