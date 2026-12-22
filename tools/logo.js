// Derives the one-colour glyph of the menu bar (branding/logo-tray.svg) from the icon of MatBiz. Nothing is drawn here: branding/icon.svg and
// branding/icon-bleed.svg are copies of the main repository MatBiz (Matthix.Apps docs/ICONS.md, section 6), and the glyph is that icon without its tile.
//
//   node tools/logo.js            (then: cd tools && npm install && node render-icons.js)
'use strict';

const fs = require('fs');
const path = require('path');

const branding = path.resolve(__dirname, '..', 'branding');

// The icon without tile, gradients, shadow and comments, every shape black. A template image of macOS uses the alpha alone: the modules keep the
// strength they have in the icon, the plus of the fourth module is cut out of its sheet instead of being drawn on it.
function glyph(icon) {
  const body = icon
    .replace(/<!--[\s\S]*?-->/g, '')
    .replace(/<defs>[\s\S]*?<\/defs>/, '')
    .replace(/\s*<rect[^>]*fill="url\(#tile\)"[^>]*\/>/, '')
    .replace(/^[\s\S]*?<svg[^>]*>/, '')
    .replace(/<\/svg>\s*$/, '')
    .replace(/ filter="[^"]*"/g, '')
    .replace(/fill="(?:url\(#paper\)|#FFFFFF)"/g, 'fill="#000000"');
  const plus = body.match(/<path[^>]*stroke="[^"]*"[^>]*\/>/);
  const sheet = body.match(/<g transform="([^"]*)">\s*(<rect[^>]*\/>)/);
  if (!plus || !sheet) throw new Error('branding/icon.svg looks different now: adapt tools/logo.js');
  const cut = plus[0].replace(/stroke="[^"]*"/, 'stroke="#000000"');
  const [x, y, width, height] = ['x', 'y', 'width', 'height'].map((name) => Number(sheet[2].match(new RegExp(` ${name}="([^"]*)"`))[1]));
  const mask = `<mask id="plus" maskUnits="userSpaceOnUse" x="${x}" y="${y}" width="${width}" height="${height}">` +
    `<rect x="${x}" y="${y}" width="${width}" height="${height}" fill="#FFFFFF"/>${cut}</mask>`;
  // the place of the fourth module lies under its sheet: seen through the plus it would fill it again
  const shapes = body.replace(/\s*<rect[^>]*fill-opacity="0\.22"[^>]*\/>/, '')
    .replace(plus[0], '')
    .replace(sheet[2], sheet[2].replace('/>', ' mask="url(#plus)"/>'));
  // the four modules fill the glyph (in the icon the tile around them does)
  return `<svg xmlns="http://www.w3.org/2000/svg" width="256" height="256" viewBox="47 42 164 164">\n` +
    `  <!-- MatBiz in one colour, for the menu bar: written by tools/logo.js from icon.svg. -->\n` +
    `  <defs>${mask}</defs>\n${shapes.split('\n').filter((line) => line.trim()).join('\n')}\n</svg>\n`;
}

fs.writeFileSync(path.join(branding, 'logo-tray.svg'), glyph(fs.readFileSync(path.join(branding, 'icon.svg'), 'utf8')));
console.log('Written: branding/logo-tray.svg');
