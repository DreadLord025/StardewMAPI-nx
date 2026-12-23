#pragma once

/*
 * Nintendo Switch Horizon FS (the FAT layer behind sdmc:) rejects non-ASCII
 * file names: fsFsCreateFile/OpenFile return ENOENT for UTF-8 names, so any
 * mod data or mod-created file with Cyrillic/CJK/etc. in its name cannot be
 * stored on the SD card under its original name.
 *
 * sd_names_install() wraps the newlib "sdmc" devoptab in-process and maps
 * non-ASCII bytes (and '%') in every path/file name to ASCII "%XX" escapes on
 * the way to the filesystem, decoding them back in directory listings. Both
 * the native launcher mirror and the managed Mono/SMAPI/mod System.IO calls
 * (which go through the same newlib devoptab) then see original UTF-8 names
 * while the SD card holds plain ASCII names.
 */
void sd_names_install(void);
