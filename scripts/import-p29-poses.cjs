// Atlas import only. Each cell stays intact, including its original alpha.
// Run with Node + sharp and the two transparent source atlases described in docs/assets/p29-motion-prompts.json.
const sharp = require('sharp');
const path = require('node:path');
const fs = require('node:fs');
const assert = require('node:assert/strict');
const root = path.join(__dirname, '..');
const folder = path.join(root, 'src', 'DesktopPet', 'Assets', 'Pet');

async function unpack(file, groups, cell, size, offsets) {
    const atlas = sharp(path.join(root, 'artifacts', 'imagegen', 'p29', file + '.png'));
    const meta = await atlas.metadata();
    const columns = groups.reduce((sum, [, count]) => sum + count, 0) / 3;
    assert(meta.hasAlpha && meta.width === columns * cell && meta.height === cell * 3);
    let i = 0;
    for (const [group, count] of groups) {
        const dir = path.join(folder, group);
        fs.mkdirSync(dir, { recursive: true });
        for (let j = 0; j < count; j++, i++) {
            const input = await atlas.clone().extract({
                left: i % columns * cell, top: Math.floor(i / columns) * cell, width: cell, height: cell
            }).resize(size, size).png().toBuffer();
            const pixels = await sharp(input).ensureAlpha().raw().toBuffer();
            let bottom = -1;
            for (let p = 3; p < pixels.length; p += 4)
                if (pixels[p] >= 110) bottom = Math.floor((p - 3) / (4 * size));
            const left = offsets[i] ?? 24;
            const top = 227 - bottom;
            assert(bottom > 0 && top >= 0 && left + size <= 256 && top + size <= 256);
            await sharp({ create: {width: 256, height: 256, channels: 4, background: '#00000000'} })
                .composite([{ input, top, left }]).png().toFile(path.join(dir, group.toLowerCase() +
                    '_' + String(j).padStart(3, '0') + '.png'));
        }
    }
}
(async () => {
    await unpack('rest', [['Sit',6],['LieDown',6]], 362, 212,
        [23,21,19,19,15,15,18,21,23,26,27,27]);
    await unpack('expressions', [['Wag',3],['Tilt',3],['Blink',3]], 418, 206, []);
})().catch(error => { console.error(error); process.exitCode = 1; });
