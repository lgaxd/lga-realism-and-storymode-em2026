# Story Mode: one continuous history, from any Start Date to forever

A Story Mode career may begin in 2000 and be played into the 2030s and beyond. The Eras (ADR 0005) must connect: the players of each time appear when history reaches them, the real calendar runs every year it has data for, Historical Events change the game on their dates, and when history runs out the game goes on by itself, as a tycoon game does once its story is over.

## Decision

- **Debuts**: every real player the archive shows on a team (about 15,000 with HLTV's players, story/debuts.json, tools/storydata/debuts.py) whose career began after the Start Date enters the world a year before his first real match, as a free agent: his real name, birth date, country and roles, the level he had then, and as potential the best level he ever reached, give or take 10%. Nothing makes him join the team he really joined (ADR 0002), and his growth is the career's. A player never enters before 16. Each Debut takes the place of a newcomer the game owes for a retirement, so the world does not grow.
- **Team debuts**: every notable real team (ever among the 60 best of its time; not academies or female teams, about 1,060) is founded on the day it was first seen, with its real name, country, level and logo. The real players who came up with it sign for it that day instead of entering a year earlier, and so do the players of its first roster who are free. Players under contract elsewhere are not taken (ADR 0002). A team takes its later names on their dates, unless it is the player's own club.
- **Every team fields five**: the Debuts only take the places of retired players, so the players would not grow with the teams, and the game keeps a team short of five out of every tournament. Each day, every AI team short of five that is not playing a tournament completes its squad: a free agent of its Subregion at about its level first, then players the game invents for it (its country, a little below its level: that of its players, or history's for the team). The world grows with its teams.
- **Nobody leaves history but by retiring**: real teams never break up in a career, even those that folded in real life; players stay in the world until they retire, as the game retires them with age. Only the invented clans of the 2000 and 2001 worlds break up, each on its own day of 2002, once the real scene has grown: the game's own disbanding (every member's contract ends, and the team is out of rankings, tournaments and the market), never the player's club, never mid-tournament. Their players retire with them.
- **The calendar to the end of history**: the last year of data was captured part-way through (complete until the end of May 2026); the rest of that year is the game's own calendar, without the Majors the real one already has. Later years are the game's calendar, every year.
- **Historical Events play**: each Game Update and Historical Event of data/story/game_updates.json arrives as news on its date. Map pools change as they really did (the game's yearly random draw waits until history runs out). A reworked map costs everyone part of his familiarity with it. Balance patches make an attribute count more or less in match strength from then on. A new version unsettles players for two months, some more than others. Prize money rises and falls with the economy of the time, where the archive has no real prize.
- **After History**: one to three Invented Events a year, of the same kinds, and a new version of the game every 10 to 15 years. They are drawn from the career and the year, so a career always gets the same ones.
- **Start Dates**: a start pack for every January 1 from 2000 to 2026, plus key dates.

## Considered Options

- **Debuts at their real debut date, or into their real team**: closer to history, but it plays history for the player (ADR 0002).
- **Debuts at their real peak level**: stars from day one, and nothing for a career to develop.
- **Real teams folding on their real dates** (unless among the best 30 then): closer to history, but a team the career made strong would vanish for a reason the career never saw.
- **Leaving the game's own newcomers as they are**: the world would grow by every Debut.
- **Nothing After History**: the career would stop being playable in 2026.

## Consequences

- A Debut needs his photo in story/debuts/photos (logos.py photos out/debuts).
- Two real players can share a nick; the later one gets a number after it. More than a thousand do, so their photos are kept by wiki page (story/debuts/photos/pages), not by nick, and a portrait found by nick is used only if the real name or the country agrees.
- A real player the reference database does not know has the profile of another of his level, and leading has nothing to do with level. Those the wiki shows as in-game leaders (their role, their page's introduction, or its category in 2018) get a Leader to match, the higher the better they became, from the day they enter (tools/storydata/leaders.py, after debuts.py). Careers already under way get it once.
- The Era panel shows invented game versions; Eras themselves end with CS2.
