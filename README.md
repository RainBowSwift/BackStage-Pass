This is a mod that adds a settings panel to Stage Tour's Tour menu. Where you can choose which songs the tour is allowed to offer you, by artist, genre, year, decade, source, difficulty, or an entire Clone Hero setlist. Then you play the tour as normal, but only from that pool. You can save your setups as loadouts and swap between them.

Once you have all of your folders set in the .ini file(s) the mod will scan each folder. The mod will show everything you have ie artist, years, decades, source, setlist, etc.

Picks across different tabs are OR'd. So, if you pick Metallica in the artist tab and then rock on genres tab songs matching either stay in the pool. So, the song pool will consist of only Metallica and rock songs. Or if you pick 1980s in the decades tab and rock in the genres tab. The song pool will consist of songs from any genre from the 1980s and rock songs from any decade/year

Combos are AND'd. If you want something narrower. For example, if you choose in the combos tab for the decades 1980s and genres rock. Songs in the song pool will only consist of rock songs from the 1980s. So, the combos tab lets you stack conditions where a song must match all of them. You can have several combos, and they're OR'd with your tab picks.

## Setlist

So, in clone hero you can make various different setlist. So, for example you can in clone hero make a setlist say with all of your favorite songs that you have. Then BackStage Pass (the mod) will scan all your setlist, and they will show up in the setlist tab. So, when you choose a setlist the song pool will only consist of the songs in that setlist. So, you can have a tour with the song pool filled with all your favorite songs. The setlist can also be OR'd with the other tabs. So, you can have a setlist with all your fav songs selected and if you wanted to add some songs from the official stage tour songs you can.

**Telling BackStage Pass where your setlists are:** you need to add your Clone Hero setlist folder to the .ini file. Open `UserData\StageTourTourFilter.ini` (it's in your STAGE TOUR folder), add a line like the one below, save it, and restart the game. You can add one line for each folder that has .setlist files.

```
SetlistFolder=C:\Users\YourName\Documents\Clone Hero\Setlists
```

BackStage Pass also checks `UserData\Setlists` and the default Clone Hero setlists folder (`Documents\Clone Hero\Setlists`) on its own. If you've changed your Clone Hero setlist location, or your setlists are anywhere else, they won't show up in the Setlists tab until you add the folder this way. If you don't see the .ini file yet, run the game once and change any option in the panel so it gets created.

## The Official Setlist

Speaking of the official setlist. In pic 2 you can see it says Tenacious D (custom) and Tenacious D (Stage Tour Official). BackStage Pass has a filter setting built in to identify what's a custom song and what's an official song. So, if like me you have Tenacious D custom songs BackStage Pass will filter your songs, so you easily find and know which artist is the official song and what's a custom. So, if you want this specific Tenacious D or Metallica song in the song pool. Instead of selecting Metallica and getting the official Metallica song and absolutely every Metallica custom song you have added. You can easily find and add that specific stage tour song.

## Sources Tab

On pic 6 you see the source tab in there you'll see a list of all the sources you have ie rock band, rock band 2, rock band 3, green day rock band, guitar hero 3, etc. So, if you'd like a run with just the guitar hero 3 setlist or the lego rock band setlist. You can choose it and those songs will be in the song pool. Also, if you want to do a "normal" tour with just the stage tour songs. In the source tab choose stage tour (official) as a source.

## The fallback (so your pool never runs dry)

There's a fallback built in. So, if your picks are too narrow, you could end up with a pool too small for the tour to work. The mod has a minimum pool size (default 45). If your filters leave fewer songs than that, it automatically pads the pool with songs from the excluded set, so the tour still runs. The banner tells you when this happens. You can set the minimum higher or lower in Options.

## Repeat songs option

There's a toggle in Options for whether songs can repeat in the tour. This was made before the fallback was thought of. The idea being if your picks result in the pool being too small. You could turn on the repeat option. That way songs would just repeat themselves making the tour playable. So, if you have a tiny, tightly themed pool, turning repeats on keeps the tour going. With a big pool you can leave it off. Or you can turn it on if you just want songs to repeat and play them again in the tour.

## Loadouts

Every setup can be saved as a named loadout, for example "Paramore night," "Rock only," or "Favorites." So, if you choose 1980s for the decades, Green Day, Taylor Swift, and The Amity Affliction for the artist. And don't want to have to click on that every time you want to have those specific filters. You can save it as a loadout. Then choose it and those exact picks will be loaded into the pool. Click one to load and apply it instantly. You can overwrite or delete them, and they're stored in a text file, so they stay between sessions.

## Parts Tab

In pic 8 in the parts tab. It scans your entire custom songs folder and shows you out of all of them how many have guitar only, bass only, guitar and bass, drums only, etc. It specifically shows which ones have drums only. BackStage Pass has a required instruments verify check so if the song has one or both of the required instruments (guitar or bass since those are the only instruments you can play tour mode with (besides arcade)). It will be added into the song pool. Songs with neither (drums only, keys only, drums and keys) are left out. One thing to know a song can pass the check and still only have one of the two parts. In pic 14 you can see for the song Day 'N' Night by Kid Cudi. For lead notes it says 535 and for groove notes it says 0. That means that specific custom song is guitar only and vice versa. It's in your pool because it meets the requirement of having at least one instrument that being guitar. But it has no bass chart, so when you play it, pick guitar. Choosing bass for a guitar-only song won't work, and the same goes the other way for a bass-only song. So, you know that song is guitar only and doesn't have bass, so you know when you select that song not to select bass and potentially mess up the game since there's bass it won't load. Because of the required instruments verify check. Songs that don't have either guitar, bass, or both won't get loaded into the song pool.

Once you made your filter selections and hit apply filters. As you can see in pic 13 there's a banner that pops up at the bottom that shows your filters have been applied and loaded.

## Modifiers

There are modifiers you can use in the game. However, they only seem to be available in quickplay and cannot be used in the tour mode. So, I personally wanted to use them in the tour mode. So, this was added as a personal thing for me (you can use them if you want). So, I added specifically 3 modifiers (that I use pretty much all the time) which you can see in pic 15. I added all taps (F5), mirror mode (F6), and note shuffle (F7). Once turned on they apply to the next song.

## Official songs vs. custom songs

With just the 95 official songs, the mod still works well. You can do a genre run, or a decade run, which is a good way to give the base game more variety.

With a custom songs mod and custom songs, it gets much better. The catalog is much bigger (I'm running about 10,500 custom songs), so you have many more artists, genres, years and sources to filter by. Themed runs like a single-artist, or only 2000s rock. That way you actually have enough songs to be fun, and the setlists and combos tabs become much more useful.

## BackStage Pass saves your session/Only works on a new tour

So, if you're using this and you're in the middle of a tour. And for whatever reason have to save and exit (pick up your daughter from school, go to work, etc.) When you come back and launch the game again and continue your tour. BackStage Pass saves, remembers, and loads your current filters that you picked. The banner at the bottom will let you know that all your filters loaded. One thing to note is that you need to pick your filters before you start a new tour. Filters only take effect when a tour begins. So, if you are already in the middle of a tour. And want to have some filters either finish your current tour. Or start a new one. Filters won't change your current tour, so to use new filters you need to start a new Tour.

## Requirements / Install

### What you need

- Stage Tour on Steam (tested on Build ID 27382270)
- MelonLoader 0.7.3 installed for Stage Tour
- Optional, for custom songs: a custom songs mod for Stage Tour, such as [swiift's Stage Tour Custom Songs](https://github.com/swiiftex/StageTourCustomSongs). BackStage Pass reads the songs that mod scans. The filters, loadouts and the 95 official songs work without it, but you won't have as many filters as you would if you have custom songs.

### Install

1. Close the game.
2. Install MelonLoader 0.7.3 on Stage Tour if you haven't. Launch the game once so it creates the Mods and UserData folders.
3. (Optional) Install your custom songs mod and set your song folders in its .ini file.
4. Go to the [Releases page](https://github.com/RainBowSwift/BackStage-Pass/releases) and download the latest BackStage Pass zip. Extract it, then put StageTourTourFilter.dll in STAGE TOUR\Mods.
5. Launch the game and go to the Tour main menu. Press F9 to open the panel. It only appears there, not in the lounge or the pause menu.
6. Pick your filters, hit Apply filters, and start your Tour.

### Good to know

- With a big custom library, the first launch and later launches can take a few minutes while the songs are scanned. It's still working, so wait for it to finish.
- To uninstall, delete StageTourTourFilter.dll from the Mods folder.
- Your saved settings and loadouts live in the UserData folder, in files starting with StageTourTourFilter.

## Safety and how it works

- It never modifies your song folders. It only reads your library. Settings and cache files go in MelonLoader's UserData folder.
- It doesn't convert or move any of your files.
- It's built on MelonLoader 0.7.3 and doesn't touch the game's own files.
- A game update could break it. It worked and still works fine through the recent Dec 14 update but check the version if it doesn't work. Speaking of versions BackStage Pass currently works with the latest Stage Tour Build ID: 27382270
- Just to be safe I suggest playing offline.

## Disclaimer

BackStage Pass is an unofficial, fan-made mod. It is not made by, affiliated with, or endorsed by RedOctane, the Stage Tour developers. "Stage Tour" and all related names, music and content belong to their respective owners.

This mod does not contain, copy, or redistribute any of the game's code, files, or assets. That includes the game's songs and audio. It also doesn't modify the game's files on disk. It's a separate add-on that runs alongside the game through MelonLoader. It reads your own local song library and never changes your song folders.

Use it at your own risk. Mods can break after a game update. Again, to be safe play offline while testing/using this mod. Don't ask the game's developers for support with problems caused by this mod.

## AI disclosure

Claude wrote all the original code for this mod. I didn’t write any code myself.

I wanted something like this in the game. Yes, I could have suggested it in their discord. But who knows if they would ever add something like this into the game. So, I used claude to make it for me. I decided how the mod should work, tested it in-game and gave feedback on what needed changing.

## Why I made this

My favorite thing about Rock Band 4's Rivals-era "go on tour" mode wasn't the song list. It was that the game gave your library a purpose. Touring wasn't "pick whatever you want in whatever order." You had destinations and venues, and each performance could have its own rules and themes:

- A venue could have a predetermined setlist.
- A show could feature one artist, like a Paramore only setlist.
- Another venue could let you pick your own setlist from your whole library.
- Another could restrict you to a genre, like rock, but let you choose the individual songs.

You'd be playing a Paramore show" or a rock show, and then you picked from the songs that qualified. That made a big library feel like an actual touring career instead of a giant list in quickplay.

Stage Tour's Tour mode is a great base for this, but it offers songs from everything, with no way to say "this run is only Green Day" or "only rock from the 2000s." This mod adds that control. The idea is the same: you set the theme, and the tour builds from it.

## Feedback wanted

I've tested BackStage Pass extensively on my own setup, but I want to make sure it works well for everyone before I fully release it. If you like what you see and want to try it, I'd love your feedback. You can download the mod from the Releases page. If you do end up using BackStage Pass, whether it's a bug, a suggestion, or just "this worked great for me," please open an Issue (click the Issues tab at the top of this page, then New issue). Any feedback is welcomed!!

## Made something with BackStage Pass?

You're free to use and build on this mod under the MIT license. If you add to it or make it better, I'd love to hear about it. Please open an Issue or send me a message, or send your improvements as a pull request. Please keep the copyright notice and give credit.
