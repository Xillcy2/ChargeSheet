Charge Sheet 0.1.4
Requires the newest Meitou. Built and tested on 0.48.0. The sheet draws its page and buttons again in the Meitou interface style.

CHARGE SHEET - a code mod for Meitou (Kenshi)
=============================================

Every one of your characters carries a charge sheet: a paper that says why the world is after them.

The paper sits in the character's inventory. Hover over it for the status, the bounty and the four newest entries;
right-click it to read the whole sheet. It explains:

- Bounties: the crime, who saw it, who booked it and for how much, how long it lasts, and how it ended (paid, pardoned,
  run out, cleared in conversation).
- Attacks: who attacked and why. An arrest for a bounty, bounty hunters, being caught in a crime just now, a disguise
  seen through, being an escaped slave or prisoner, a conversation line (prejudice included), a raid, being hired to
  attack, your squad hitting theirs first, defending their own, bandits, a faction that hates you (and the last thing
  that made it hate you), animals, or "unknown" when the game gave no reason.
- Conversations: the exact line that started a fight, who said it to whom, and what it was limited to. When a line is
  said only to some races (the Holy Nation's, for example), the sheet names the squad member whose race it was said for,
  not just the one being spoken to: "This line is said only to Scorchlander, Hive Worker Drone, Hive Soldier Drone,
  Shek, Hive Prince: Fearful is a Hive Worker Drone."
- Arrest and jail: who carried them off, whose cage, the bounty, the sentence and the bail; release, escape, slavery and
  freedom; executions in a cage; and how a character died, off screen and being eaten included.
- Faction drops: the faction, how much, and what your character did.

The mod only writes and shows. It never changes a fight, a bounty, a relation or anything else in the game.


HOW IT KNOWS
------------
It reads no log: not the action log (log_actions.txt) and not the dialogue log. The game itself tells the mod, at the moment things happen:
crimes and bounties, the check the game makes before a fight starts, every blow, deaths, arrests and cages, being carried off, faction
relations, raids, your replies in a conversation, and every conversation line as it is said.

For an attack the sheet looks at the attacker and your character as they are at that moment and takes the first of these that holds: an
arrest, bounty hunters, a crime seen just now, a disguise seen through, an escaped slave or prisoner, a hostile line the attacker's squad said
to yours in the last game hour, a raid or an army on the march, a contract, your squad hitting theirs first in the last six game hours,
defending their own, an animal, bandits, a faction hostile to you. When none of them holds, it gives the game's own note: the words the
game's event log and action log use for the fight ("its goal Attacking enemies (16)").

A conversation line counts only when it set off hostility (an attack, an arrest, an alarm, a war); the sheet quotes it and says why it was
said to your squad. An attack is written when the fight really starts (or, when its start was not seen, at the first blow).

The notices at the top of the screen also go into the game's dialogue log (Overview).


WHAT IT COSTS
-------------
The game runs every system 30 times a game second (more at higher speeds), so the mod does as little as it can there:
- A tick in which the game told it nothing costs it almost nothing and makes no garbage. The roster, the papers, the clean-up
  and what the paper shows are done once a game minute (about every 55 ticks).
- A conversation line between two NPCs (most lines in a town) costs it two reads of the character table and nothing else.
- Blows in a fight are kept as plain values, so a fight makes almost no garbage for the game to clean up.
- The game's text is asked again only when a paper's name changes (a copy replaced, a sheet started or ended): asking it
  makes the game rebuild every shown text and its research, craft and machine panels. Up to 0.1.1 the mod asked it after
  every change to any sheet, about once every two to three real seconds in a fight.
- Its code is compiled in the background while the game starts, so the first fight does not stop the game for a moment.
Measured on a busy test world (40 of your people, 6 of your animals, 1,500 NPCs, a full ground), the game's own way of
compiling code, against 0.1.1 on the same test:
  quiet, 2 game hours        1.2 microseconds per tick (0.1.1: 2.6), 0 text refreshes (2)
  first fight, 1 game hour   4.4 microseconds per tick (20.2), slowest tick 4 ms (29 ms), 0 text refreshes (43)
  another fight              3.1 microseconds per tick (10.0), 0 text refreshes (42)
  an NPC's line to an NPC    7 nanoseconds, no garbage (59 ns, 112 bytes)
The test is part of the mod's source (ChargeSheetCheck, "perf"; run-perf.bat).


SETTINGS (Esc > Settings > Mods > Charge Sheet)
-----------------------------------------------
  Notices                  A line at the top of the screen when something is written on a sheet (at most one an
                           hour per person and kind; when many people get one at once, one line names them). (On)
  Record relation drops    Write on the sheet when a faction likes you less because of what this person did. (On)
  Entries kept             How many entries each sheet keeps, 20 to 200; the oldest go first. Entries about a bounty
                           that is still open are always kept. (60)

Changes take effect at once.


THE PAPER
---------
- It weighs nothing, is worth nothing and cannot be sold. It is never locked (a locked item would count as shackles).
- Slavers and looters do not take it. If it leaves the character anyway (dropped or given away), a new copy arrives at
  the next game minute; with a full inventory it arrives as soon as a cell frees up. The stray copy reads
  "VOID: superseded" and is no longer kept up to date.
- Recruits get a sheet when they join. A character who leaves your faction, or a body that is gone, loses their sheet.


GOOD TO KNOW
------------
- The sheets are saved with the game (beside the save, as other code mods' data). A save made before the mod starts
  with fresh sheets. Meitou's "Import game" keeps the sheets and papers (checked with the game's own import code,
  not yet in a played import).
- The texts are in strings\en.txt. A translation goes in the same folder (for example strings\de.txt, same keys) and
  old entries are shown again in the new language.
- Console command: chargesheet (shows the mod's state).
- Before removing the mod, drop the papers: what the game does with an item whose mod is gone has not been tested.


REQUIREMENTS AND INSTALL
------------------------
The newest Meitou (built and tested on 0.48.0). Put the ChargeSheet folder in Kenshi\mods and enable
Charge Sheet in the Meitou launcher (code mods go last in the list). It was checked together with 21 other Meitou mods
(Kenshi Ultimate Overhaul, Who Is Talking, Dialogue Unframed, Looter Limits and others) in Meitou's mod check, with no
clash.


CHANGES
-------
0.1.2  Lighter on the game. It no longer makes the game rebuild all its shown text after every change to a sheet (only when
       a paper's name changes), does its upkeep once a game minute instead of every tick, leaves NPC-to-NPC conversation
       lines at once, keeps no garbage from fights, stops re-reading the whole character list when one of your animals is
       hit, and compiles its code in the background at the start (no pause at the first fight). When more than two people
       get the same kind of notice in one game minute (a raid on the whole squad), the rest share one line ("Also new on
       the charge sheets of ..."). Two time limits (an attacker's reason for a carry, the carrier of someone eaten) are now
       checked where they are read.
0.1.1  An attack by a faction that hates you named the deed that made it hate you as "something done" when that deed was the one that
       turned it hostile, and never named a crime, trade or a conversation as the cause: it now names the deed or the cause.
       An attack with no reason found now gives the game's own note (the goal that picked the fight, or what started it, in the words of
       the game's event and action logs), and so does "defending their own". New section "How it knows".
0.1.0  First release.
