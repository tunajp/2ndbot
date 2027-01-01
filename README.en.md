# 2ndbot

A BOT that lives in Second Life as a resident. Built on
[LibreMetaverse](https://github.com/cinderblocks/libremetaverse), it chats
with people nearby using an LLM (Gemini by default).

[日本語版 README](README.md) / [Project page](https://tunajp.github.io/2ndbot/?lang=en)

What it can do:

- Conversation in local chat and IM, with per-person memory that survives restarts
- Natural actions from conversation ("let's dance" → sits on a dance pad,
  "dance for me" → dances solo, and so on)
- Scheduled patrols to favorite places by time of day, plus autonomous
  behavior per place (wander, sit, stand, idle)
- Message board, shared notes and blacklists among close friends
  (only what is explicitly entrusted is shared)
- Hands out its manual as a notecard and kindly corrects vague requests
- Auto-restart on unexpected disconnects (systemd); login failures are
  retried in-process with backoff (30s → 1m → 2m → 5m cap). Transient
  network errors are retried for up to 12 hours, while permanent failures
  (e.g. a wrong password) stop after 2 attempts and unclassified failures
  after 5, so repeated authentication failures cannot lock the account.
  Retries are logged with a `login retry:` prefix. Log rotation, memory watch

## Requirements

- .NET 11 SDK to build / .NET 11 runtime to run (not needed for
  self-contained publishes)
- Linux (verified on Ubuntu 24.04) / Windows. macOS binaries exist but are
  unverified (see below). The network must allow UDP connections to
  Second Life (on a cloud VM, pick an environment that does not block
  outbound UDP)

Main dependencies: LibreMetaverse / Betalgo.Ranul.OpenAI /
LibNMeCab.IpaDicBin / GalMoji

## Install

Prebuilt binaries (Linux / Windows / macOS) are on GitHub Releases.
Download, extract, and start with `./2ndbot --setup`. To build it yourself:

```bash
git clone https://github.com/tunajp/2ndbot.git
cd 2ndbot
cp samples/settings_sample.xml .settings.xml
# edit .settings.xml with the account and API keys (see below)
dotnet run
```

### macOS (unverified)

The macOS builds (`osx-arm64` for Apple Silicon / `osx-x64` for Intel) are
only verified to build; running them is unverified and the voice native
libraries may not work. They are also unsigned, so Gatekeeper will block
them. After extracting, run:

```bash
chmod +x 2ndbot
xattr -dr com.apple.quarantine ./2ndbot
./2ndbot --setup
```

If it is still blocked, choose "Open Anyway" in
System Settings → Privacy & Security.

## Quick start (minimal setup)

1. Prepare a Second Life account for the BOT (separate from your main
   account is recommended). See "Preparing a sub-account for the BOT"
   below for account creation, appearance, Scripted Agent registration
   and prohibited behavior.
2. Run `./2ndbot --setup` and answer the questions (it creates
   `.settings.xml` for you; you can choose English at the start).
   Or copy `samples/settings_sample.xml` and edit it by hand.
3. A Gemini API key makes conversation easy (free from Google AI Studio).
   Put it in `<gemini_apikey>` in `.settings.xml`. Without a key the BOT
   still starts, but cannot hold a conversation.
4. Start with `./2ndbot` (`2ndbot.exe` on Windows, `dotnet run` from
   source). `Login success` in the console means it worked. Talk to the
   BOT in-world.
5. Patrols, the friends list, dances etc. are optional. `--setup` creates
   a BOT folder (`bots/<firstname>_<lastname>/`) with sample files; edit
   only the ones you want to use.

## Preparing a sub-account for the BOT

Running the BOT on a dedicated sub-account, separate from your everyday
account, is recommended. Here is the preparation flow and the points to
watch, for first-time users.

### 1. Create the account

- Create a new account at [secondlife.com](https://secondlife.com/).
  The username (firstname) is hard to change later, so choose it as the
  name people will call the BOT.
- Recently created accounts never pick a lastname; internally they are
  treated as `Resident`. If your name has no lastname, put `Resident`
  in the lastname setting (in `--setup`, just press Enter for
  `Resident`).
- The password ends up in `.settings.xml` in plain text. Use a password
  dedicated to the BOT, not shared with your main account or other
  services. Keep `.settings.xml` at mode 600 and out of Git and shared
  folders.
- Accounts with two-factor authentication (MFA) enabled may not be able
  to log in from this BOT. Be careful with MFA on the BOT account.
- Creating many accounts in a short time can be flagged as spam. Create
  only what you need.

### 2. Set up the appearance

- A default avatar screams "freshly made BOT" and makes people
  suspicious. Log in once with a viewer, dress the avatar, and set up
  hair and an AO (animation overrider) before running it as a BOT.
- Complex mesh avatars and heavy clothing take long to load and can
  make the connection unstable. Light gear is safer.
- To use gestures, activate them in the viewer first. Inactive
  gestures cannot be played from the BOT (gesture settings live in the
  BOT folder's `gestures.json`).
- Set the login location to a quiet place (your home or land), not a
  crowded Welcome Area, for a stable connection.
- If the account's maturity rating is General only, it cannot enter
  Moderate or Adult regions. Check the setting on secondlife.com
  against your patrol destinations. Some land also restricts entry
  based on payment info on file.

### 3. Identify it as a Scripted Agent (required)

In Second Life, an account operated mainly by software is called a
**Scripted Agent**, and you are required to identify it officially.

1. Log in to [secondlife.com](https://secondlife.com/) with the BOT
   account.
2. Open **Account > Scripted Agent Status** in the account dashboard.
3. Set the account as a Scripted Agent.

Once identified, Second Life's systems recognize it correctly as a BOT,
and estate owners can use the "restrict identified Scripted Agents"
setting. Always set this before regular operation.

Reference: [Trust & Safety Tuesdays: Scripted Agents and You](https://community.secondlife.com/news/featured-news/trust-safety-tuesdays-scripted-agents-and-you-r11368/)

### 4. Prohibited behavior

The official Scripted Agent policy mainly prohibits or restricts:

- **Traffic inflation**: placing BOTs to artificially increase land or
  region visitor counts, or to gain an unfair search advantage, is
  prohibited. The BOT should be present for a legitimate purpose
  (conversation partner, guide, etc.).
- **Automated message limit**: automated sends from Scripted Agents
  operated by the same user are capped at **5,000 per day in total**,
  counting IMs, group messages, invitations, item offers, etc.
- **Respecting privacy**: using the BOT to obtain information by
  bypassing residents' privacy settings is prohibited.
- **Automated Mainland purchases**: automatically buying Linden Lab
  owned Mainland is prohibited.
- **Respecting estate restrictions**: do not enter estates that
  restrict identified Scripted Agents.
- The usual Second Life rules (Terms of Service, Community Standards)
  also apply, of course. Do not bother other residents (following
  them around, indiscriminate solicitation, etc.).

### 5. Operational notes

- While logged in to the BOT account with a viewer, the BOT program
  cannot log in (and vice versa). Stop the BOT before entering with a
  viewer to adjust appearance, and quit the viewer before starting the
  BOT again.
- Check in on where the BOT is and what it is doing from time to time.
  Making sure it is not stuck somewhere unintended or bothering people
  is the operator's responsibility.

## Configuration

`.settings.xml` lives next to the executable. Per-BOT files
(friends.json etc.) live in the BOT folder. Keep files containing
credentials at permission 600 and out of Git (already in `.gitignore`).

### .settings.xml (required)

Copy `samples/settings_sample.xml` and edit. Main fields:

| Field | Description |
| --- | --- |
| `firstname` / `lastname` / `password` | The Second Life account. Newer accounts have no lastname and are treated as `Resident`; if your name has no lastname, keep `Resident` |
| `start` | Login location (`last` for the previous place) |
| `nickname` | Names the BOT reacts to when called. Multiple elements allowed. The firstname (account name) and the full name (when the lastname is not Resident) always work as nicknames even if not listed, so e.g. English speakers can call the BOT by its account name even when the configured nicknames are Japanese only |
| `home` | Home destination `Sim/X/Y/Z` |
| `bed` | UUID of the object to sit on for "rest" |
| `gemini_apikey` | If set, conversation uses Gemini from startup |
| `gemini_model` | Gemini model name (optional; tried first when set) |
| `openai_apikey` | For OpenAI / ChatGPT |
| `openai_model` | ChatGPT model name (optional; tried first when set) |
| `intent_mode` | Intent routing: `tag` (default), `auto`, or `decision` (see below) |
| `active_group` | Group to activate on login (unset/empty/`none` = none) |
| `owner` | The owner's name (`Firstname Lastname`; strong operations like exit and patrol stop are owner-only) |
| `owner_uuid` | Optional. When set, the owner is identified only by UUID; if absent or invalid, name matching is used |
| `data_dir` | BOT data folder (default `bots/<firstname>_<lastname>/`) |
| `first_person` | First-person pronoun (default 「ボク」; set `I` for English) |
| `language` | Language `ja` / `en` (default `ja`); written by `--setup` |

The conversation API is Gemini if a Gemini key is present, otherwise
ChatGPT. The BOT replies in the language the other person is speaking.

### Conversational requests (phase 2)

Ask for help, the manual, version, link or current location, or request dancing, sitting, standing, wandering, stopping, resting or gal-moji on/off. L2 requests also cover follow, home, teleport, group, chat mode, random speech, attach/detach and sitting on an object UUID. Information is delivered separately with a deterministic result. The BOT validates one trailing `[[intent:...]]` tag and also accepts the older `[[action:...]]` format. By voice the speaker cannot be identified, so only utterances addressed to the BOT can request the version, topic link or current location, or dancing, joining a dance, sitting on a nearby chair, standing, wandering, stopping or resting. A movement runs only after the confirmation prompt, when someone replies by voice within 45 seconds with "<BOT name>, yes, do it". A specific seat, following, teleporting, groups and items are not accepted by voice alone. Existing message-board and memory parsers remain in place.

**Every conversational L2 request requires confirmation.** After reviewing the summary, the same person must reply with just “yes” or “no” in the same channel within 90 seconds. Ambiguous replies or another message discard the pending request. In public chat the details are sent by IM, and the confirmation is given in public chat. Permissions and targets are rechecked before execution. Explicit legacy commands remain compatible and execute directly without this confirmation.

For example, say “go to the usual place”, “please teleport to Region Name/128/64/20”, “switch the group to Cats”, or “turn random speech off”. Place names only match patrol places marked `Askable: true` in `patrol.json`. Coordinates, names, UUIDs and modes are extracted strictly from the original message; missing values do not execute, and ambiguous names are clarified first. Model-generated arguments are not used. L2+ cannot be executed through conversation tags. L3 (exit, patrol pause/resume) can be asked conversationally by the owner via IM only, always with a 90-second yes/no confirmation.

Shared notes also accept “please remember for everyone: meeting tomorrow”, and the blacklist accepts “please add Alice to my blacklist”. Blacklist names must resolve uniquely in the close-friend list.

Default permissions: L0/L1 (reads and reversible self-movement) are available to everyone; L2 (follow, home, teleport, group, chat mode, random speech, attach/detach) requires a close friend from `friends.json` or the owner; L2+ (channel chat, button click, appearance, shoot) requires the owner via IM; L3 (exit and patrol) requires the owner via IM, with confirmation for conversational requests. The existing shared-note, blacklist and message-board features also require the owner to be in `friends.json`. People can delete their own conversation memory. Owners are matched by UUID when configured, otherwise by account name; close friends are matched by UUID. Unaddressed public messages cannot run L2 or above. Legacy commands use the same permissions and must start at the command position.

The `intents` section of `security.json` overrides minimum permissions by tier or intent. Values are `other` (everyone), `friend` (close friends and owner), and `owner` (owner only). For example, the following allows everyone to use L2, except teleport which still requires a close friend. **This lets strangers execute the other L2 legacy commands.**

```json
{ "intents": { "l2": "other", "teleportCommand": "friend" } }
```

Individual settings take precedence over tier settings. L2+/L3 cannot be relaxed; unknown names and invalid values are ignored in favor of safe defaults. Changes are reloaded without restarting, and malformed JSON retains the previous settings. Existing close-friend requirements for shared notes, messages and the blacklist are unchanged.

On Gemini installations with access to the decision models, add `<intent_mode>auto</intent_mode>` or `<intent_mode>decision</intent_mode>` to the BOT configuration to prefer decision-based intent classification. It tries `gemini-decision-1`, with `gemini-decision-2` as the model fallback; failures and timeouts fall back to the reply tag, without double execution. The default `tag` makes no additional API calls. The optional modes incur separate API usage and cost, not counted by the conversation reply daily limit. ChatGPT uses only the common tag path regardless of this setting, with the same L0–L2 capabilities.

### Language files (lang/*.json)

Setup questions, canned replies (apology on error, manual offers,
version reply, message-board replies, etc.), command keywords, the
message board / shared notes / blacklist patterns (the `board`
section), the topic pool for restarting a stalled conversation (the
`topic` section) and the patterns that pick up birthdays / time zones
from conversation (the `extract` section) live in JSON language files,
`lang/ja.json` (default) and `lang/en.json` (.resx is not used because
it does not fit single-file publishing). Switch with
`<language>ja|en</language>` in `.settings.xml` (Japanese if absent).

- Put `lang/<language>.json` in the BOT folder to override the bundled
  file, add translations or change wording (same style as
  gestures.json)
- Missing keys fall back to Japanese. For a new language, add e.g.
  `lang/fr.json` and set `<language>fr</language>`
- Command keywords (the `commands` arrays), message-board patterns
  (the `board` arrays) and extraction patterns (the `extract` arrays,
  the `cities` table, time-of-day `periods`, `monthNames`) are merged
  from every language file found, so Japanese commands keep working in
  English mode (and vice versa), and adding a language file such as
  `lang/fr.json` makes messages, birthday and time-zone pickup work in
  that language too (even without selecting it). Message-board replies
  come back in the language of the pattern that matched
- `board` patterns are regular expressions and must start with the `^`
  anchor. The recipient is captured as `(?<name>...)` and the text as
  `(?<body>...)` (keep the separator between name and text strict, like
  the colon in "tell ○○: message"). Patterns missing a required group
  or the anchor are disabled and logged; broken or slow patterns count
  as no match. An ambiguous recipient (two close friends with the same
  name) is refused
- The topic pool (`topic.topics`) is not merged; a topic is picked from
  the other person's language pool (Japanese if missing)
- `extract` patterns are regular expressions. `birthdayMonthDay`:
  group 1=month, 2=day; `birthdayDayMonth`: 1=day, 2=month;
  `birthdayMonthNameDay`: 1=month name, 2=day; `birthdayDayMonthName`:
  1=day, 2=month name. `cities` maps city names to UTC offsets in
  minutes (standard time), `periods` maps time-of-day words to a
  representative hour, `monthNames` maps month names to month numbers.
  `{city}` in `cityResidence` and `{period}` in `periodPatterns` are
  replaced with table entries (`{period:min2}` only for words of 2+
  characters). The `extract` sections of the bundled `lang/ja.json` /
  `lang/en.json` are worked examples
- Logs stay in Japanese; they are for the operator

The manual notecard is handed out in the requester's language: if the
request contains hiragana, katakana or kanji, the Japanese version is
given, otherwise the English version. The Japanese version is the BOT
folder's `notecard.txt` (or the bundled `samples/notecard_sample.txt`), the
English version is the BOT folder's `notecard.en.txt` (or the bundled
`samples/notecard_sample.en.txt`); if neither file exists for the wanted
language, the other language is given instead. A language can also be
requested explicitly with "{nickname} manual in japanese" /
"（nickname）日本語の説明書" or "{nickname} manual in english" /
"（nickname）英語の説明書" (each version says so at the end).

### friends.json (close friends)

Copy `samples/friends_sample.en.json` into the BOT folder as `friends.json` and edit.
Without the file the list is empty (messages etc. unavailable). Edits are
picked up without a restart.

Only close friends can use the message board, shared notes and
blacklists. Nothing is shared with people outside the list.

The file is an array with one entry per person. Replace the sample
dummies (`Example Resident` etc.) with real close friends; add as many
entries as you need.

| Field | Required | Description |
| --- | --- | --- |
| `Name` | yes | Account name (`firstname lastname`, not the display name). Used to resolve message recipients by name |
| `Uuid` | yes | The person's UUID (avatar key). Identity is checked by this UUID, not by display name or `Name` |
| `Reading` | optional | How to read the name |
| `CallName` | optional | What to call them |

If two entries share the same `Name`, resolving a recipient by that
name fails as ambiguous (UUID identity checks are unaffected).

Finding a UUID (where it is shown depends on the viewer and version):

- Firestorm: open the person's profile; the UUID (key) may be shown
  near the name, and the profile menu may have a "Copy Key" entry
- Official viewer: the profile may not show the UUID. Search for the
  person (People search), open their profile, and take the long string
  after the last `/` in the profile URL
- If neither works, asking the person is the surest way

If the person themselves says how to call them or how their name is
read, that takes priority over `Reading` / `CallName` and is stored
per UUID in the BOT folder's `memory/names.json`.

### patrol.json (patrols and autonomous behavior)

Copy `samples/patrol_sample.en.json` into the BOT folder as `patrol.json` and edit.
Edits are picked up without a restart. Times are judged in Japan time
(JST). See the Japanese README for the full field reference; the sample
file shows the structure (`Places` with `From`/`To` time ranges and
`Actions` such as `loiter`, `sit_pad`, `sit_chair`, `build`, `stand`,
`idle`). A place with `Askable: true` can also be asked for
conversationally by name or alias ("go to the usual place"); only
close friends or the owner can ask, with a confirmation first, and
region names and coordinates are never shown. `Askable` defaults to
false, so set it only for places you are happy to be asked about.
A place with `EventSitOnCrowd: true` (default false, for known event
venues) watches only the number of avatars within 20m: when the crowd
rises above the minimum of the last 10 minutes, it judges that an
event is starting, stops wandering, sits on the chair farthest from
the crowd's centre (the edge), and stops random speech. It returns to
normal when the crowd thins, or after 60 minutes. Only counts are
used; names and UUIDs are never kept or logged. Set it only for
places you know host events, since always-crowded places can cause
false detections. The global settings in `event-crowd.json` (mode and
sensitivity, see below) must also be enabled for it to act.
A place with `EventJoinOnCrowd: true` (default false, mutually
exclusive with `EventSitOnCrowd`) is the party counterpart: when an
event is judged to be starting, the BOT does not sit at the edge. It
moves to an open spot about 3m from the crowd's centre on its own
side, and joins in by weighting its autonomous actions toward its
existing random gestures (a dance pad stays in the candidates when
the place lists `sit_pad`). Random speech is not stopped, and no new
repetitive speech is added. If both flags are true, the safer
`EventSitOnCrowd` wins and a warning is logged. While the
volume-based quiet mode is on, no festive actions are added. Set it
only for places where joining in is welcome.

### security.json (auto-accept permissions)

Whether friend requests, teleport requests (lures), inventory offers
(objects, notecards, etc.) and group invitations are accepted
automatically, per category of sender. Edit `security.json` in the BOT
folder (see `samples/security_sample.en.json`). Edits are picked up without a
restart; a missing file or missing entries use the defaults, and broken
JSON keeps the previous settings.

| Sender | Friend request | Teleport request | Inventory offer | Group invitation |
| --- | --- | --- | --- | --- |
| Owner | yes | yes | yes | yes |
| Close friends (friends.json) | yes | yes | yes | yes |
| Everyone else | no | no | no | no |

- The owner can always do everything, as an emergency escape; this
  cannot be turned off. If `<owner_uuid>` is configured, only the UUID
  is matched; otherwise the account name in `<owner>` is used (not the display name)
- Close friends are matched by UUID from `friends.json`
- To change something, write only the entries you want under `friends` /
  `others` as `friendRequest` / `teleportRequest` / `inventoryOffer` /
  `groupInvitation` true/false. For example, to accept friend requests
  from anyone, set `others.friendRequest` to true
- Refusals are logged (`security: action=... tier=...
  allowed=false`) and the sender gets a short IM reply that does not
  reveal the criteria (e.g. "Sorry, I can't come right now." for a
  teleport request; in the sender's language when it can be detected
  from the request message, otherwise the BOT's language). Replies to
  the same person are limited to once per 10 minutes, and suppressed
  replies are logged too. Set `replyOnDeny` to false to turn the
  reply off entirely (default true)
- So that two bots replying instantly to each other cannot burn through
  the API quota, replies to the same person have a minimum interval
  (`replyIntervalSeconds`, default 10 seconds, 0 disables it; the owner
  is exempt). Bursts within the interval get a delayed reply to the
  last message only, and if instant back-and-forth continues the
  interval doubles each round (up to 300 seconds, resetting after
  10 quiet minutes). Normal human-paced conversation is unaffected
- Conversation-reply API calls also have a daily cap (`dailyApiLimit`,
  default 400, 0 disables it; resets at midnight Japan time; the day's count survives restarts via `memory/api-usage.json`). Once
  reached, the BOT stops replying. Throttling and cap hits are logged
  as `rate limit:` lines (after the first, they are summarized at
  intervals with the suppressed count, so busy periods do not flood
  the log; summaries are split by reason and partner, with the
  partner shown as the same salted hash used for reply streaks in
  `runtime-state.json` as `partner=`, never a name or UUID, so a
  burst concentrated on one partner can be traced afterwards). Requested states (patrol pause, random
  speech off, following, etc.) and guards (seasonal greetings already
  sent, reply streaks, etc.) also survive restarts via
  `memory/runtime-state.json` (partner keys are hashed; pending
  confirmations and voice history are not stored)
- Conversational intent execution has a per-person cooldown
  (`intentCooldownSeconds`, default 60 seconds, 0 disables it).
  Posture intents (sit/stand) use a shorter separate cooldown
  (`postureCooldownSeconds`, default 15 seconds, 0 disables it) so
  corrections like sitting again go through; friends get half and
  the owner is exempt. A short global cooldown remains against
  alternating spam from several people. When a cooldown or similar
  gate blocks execution after the reply, a short correction is sent
  once (at most once per 60 seconds per person). After sitting on
  request the BOT holds its posture and wandering/autonomous
  behavior will not stand it up (released by stand/stop/wander/
  follow/teleport, or automatically after 30 minutes)

### social.json (the bot's own social-media post drafts)

The bot writes a short social-media post in its own words, from its own activity (where it was, that it talked with someone, an anniversary it learned, and so on). It is not ghost-written by the operator. **Nothing is actually posted yet; drafts appear in the diagnostic log as `social: draft=...` and are saved as simple Markdown (a date heading plus the body) in `log/diary/YYYY-MM-DD.md` in the BOT folder**, so they can later be posted to X, Instagram, and future social networks. If that day's file already exists, the draft is appended instead of overwriting it.

- Materials are abstracted facts only. Personal names, UUIDs, IM contents, and message-board contents never enter the materials or the generation prompt. Headcounts stay vague, and anniversary dates and people are not passed along
- If a generated draft contains anything UUID-like, an email address, a URL, a phone-number-like string, or an @mention, it is discarded and only the reason is logged as `social: rejected reason=...`
- On days with no material (talked with nobody, etc.) it writes nothing, so there is no stream of "it was quiet today" posts
- At most once a day (at or after 21:00 JST; the hour and interval are configurable, the count is not). Generation uses the same AI as conversation (Gemini/ChatGPT) and counts toward the daily API limit
- Settings live in `social.json` in the BOT folder (see `samples/social_sample.en.json`). `enabled: false` is the kill switch, and `mode: "off"` also stops it. `mode: "post"` (real posting) is not implemented yet and still only drafts. Edits apply without restart

### greet.json (proactive greetings)

The bot can briefly greet people who stay nearby. **The default is fully off.** Start with shadow mode instead of letting it speak right away.

- Settings live in `greet.json` in the BOT folder (see `samples/greet_sample.en.json`). `mode: "shadow"` never speaks and only logs `greet: shadow would-greet ...`. After a few days, if the distance feels right, `mode: "on"` sends a short canned greeting in public chat (language file `greet.phrases`). It never uses IM
- By default only close friends, SL friends, and people with conversation memory are greeted (`target: "known"`); use `target: "anyone"` to include newcomers. Only people who stay within range and are not walking away qualify; passersby, seated people, and people at a different height (through floors) are skipped
- No greetings in sandboxes, crowds, during conversation, dancing, following, or posture hold. There is a minimum interval between greetings and a per-person interval in days; ignored greetings are not repeated. History is kept in `memory/greet-history.json`
- Distance and frequency have hard caps in code that settings cannot exceed. Broken JSON disables the feature immediately. Edits apply without restart. Suppression statistics are logged every 30 minutes as `greet: suppressed ...` (no names or UUIDs)

### event-crowd.json (event crowd detection)

When people start gathering at an event venue, the bot judges that an event is starting and keeps quiet at the edge. **The default is fully off.** Start with shadow mode to collect data.

- Settings live in `event-crowd.json` in the BOT folder (see `samples/event-crowd_sample.en.json`). Only places with `EventSitOnCrowd: true` or `EventJoinOnCrowd: true` in `patrol.json` are watched (both the per-place flag and this global setting are required). Edits apply without restart; broken JSON disables the feature immediately
- `mode`: `off` (default) / `shadow` (judge and log only; no action) / `on` (actually stop wandering, sit on an edge chair, and stop random speech). Detection never sends the owner an IM; it is only logged
- `sensitivity`: a preset. `loose` (10+ people and a rise of +5), `normal` (8+ and +4, default), `sensitive` (6+ and +3). Raw numbers cannot be set directly. The `normal` preset is provisional and will be revisited with real-world data
- The judgement watches the *rise*: arriving at an already crowded place does not trigger it; it enters only when the number of avatars within 20m has risen from the minimum of the last 10 minutes. It returns to normal when the crowd thins or after 60 minutes, with a cooldown so it does not flap at the boundary
- If it was a false detection, the owner can say "not an event" (public chat or IM; only the owner's own words count) to return to normal. It will not re-enter for 30 minutes after that
- Only counts are used; names and UUIDs are never kept or logged. While at a watched place, a summary (`event crowd: sample ...` with the current count, the window minimum/maximum, and the baseline) is logged every 5 minutes, so other presets can be re-evaluated later from the same data

### profile.json (profile management)

Manage your own Second Life profile from a file. **Without `profile.json`, nothing happens** (off by default).

- Settings live in `profile.json` in the BOT folder (see `samples/profile_sample.en.json`). Edits apply without a restart; broken JSON applies nothing
- Manageable fields: `aboutText`, `profileUrl`, `firstLifeText`, `languagesText`, `skillsText`, `wantToText`, and the advanced `skillsMask` / `wantToMask`. All are optional: **only fields you write are replaced; omitted fields keep their current profile values**. An empty string clears that field. The profile image is not managed
- How applying works: after login the bot requests its own current profile, merges only the specified fields onto the fetched values, and sends only the fields that actually differ. If the fetch fails, nothing is sent. After sending, it waits briefly, re-requests the profile, and the resulting values can be checked in the `profile:` log lines (it is the bot's own public profile, so values are logged as-is; no UUIDs)
- Changes limited to the about text and URL are sent through a route that never touches images. A full update is used only when `firstLifeText` changes, and if the fetched current image is empty in that case, sending is skipped as a suspected partial fetch (so a real image is never wiped)
- Very long about texts may be truncated by the server; byte counts are logged, so check them for long texts

### walkmap.json (walkable-area map)

This addresses getting stuck while loitering. The map-free avoidance (avoid the direction that just got stuck for the rest of that loiter session, pick the next target 3-5m away, and escape sideways as well as backwards) is always on. On top of that, the bot can record a map of where it has walked. **The default is fully off.** Start with shadow mode, which only records.

- Settings live in `walkmap.json` in the BOT folder (see `samples/walkmap_sample.en.json`). `mode: "shadow"` records only and is never used for route choice. `mode: "on"` also uses the map for route choice: targets are picked from cells with a walking track record and the unexplored cells at their edge, and the bot walks waypoints along a route that prefers known-good paths. Unknown cells carry a high cost, so exploration continues, and a path that just got stuck is avoided for a while. Recording in shadow mode for a few days before switching to on is recommended. Broken JSON disables the feature immediately. Edits apply without restart
- Recording happens only while loiter-walking (sitting, flying, following, dancing, and teleport jumps are not recorded). It remembers 2m grid cells and the success/failure of moves between them, separated by height layer
- Because the map is a location history, region names are kept out of both file names and contents: files live under `memory/walkmap/` in the BOT folder with hashed names (mode 600). The map is never shown to conversation partners or the AI, and logs contain no coordinates or region names (only a `walkmap:` diagnostic with counts and reasons every 30 minutes). Delete the `memory/walkmap/` folder to erase it
- An aggregate snapshot is overwritten to `log/walkmap.json` every few minutes: coverage (within the current 10m radius as the main figure), cell counts, success/failure distribution, freshness, reliability, edge prediction accuracy (last 7 days and all time), capacity, save-blocked state, and a cell list for drawing. Regions are labelled by role only (current place, patrol place, etc.) and no raw location history is included
- Daily metrics for before/after comparison are included as the snapshot's `daily` array (Japan-time dates, last 31 days, oldest first), persisted to `memory/walkmap/daily-metrics.json` (mode 600; a corrupt file is quarantined and saving stops, but the bot keeps running and the snapshot shows the in-memory values). No personal names, UUIDs, region names, or coordinates are included. `mode` is the last recording mode of that day (`shadow` / `on`); days with `mode: "off"` are not recorded and have no row (past rows are still shown while off). The metrics are defined as follows
  - `stuck`: how often the stuck check fired (target more than 2m away but barely moved). The same check as the `loiter stuck` log line
  - `loiterMoves`: how often loitering picked a new final target and issued the move (the `loiter move` log line; waypoint moves and post-stuck escape moves are not counted)
  - `loiterReached`: how often that final target was approached within 2m horizontally (at most once per `loiterMoves`; closed as unreached by the next target pick, a stuck event, or an interruption such as sitting/following/dancing). Reach rate is `loiterReached / loiterMoves`
  - `routesPlanned`: routes successfully planned on the map. `routeFallbacks`: planning fell back to a direct move (same cell, unreachable, etc.)
  - `routeCompleted`: routes finished by approaching the final target within 2m horizontally. `routeAbandoned`: routes cut short before completion (waypoint not reached within 30 seconds, stuck, interruption such as sitting/following/dancing/mode change, or the loiter cycle ending). Route success rate is `routeCompleted / (routeCompleted + routeAbandoned)`. A route spanning a restart counts as neither, so the sum may not match `routesPlanned`
  - `edgeSuccess` / `edgeFailure`: recorded successes/failures of moves between cells (edges), summed over all regions
  - `passableOk` / `passableFail` / `hardOk` / `hardFail`: the four edge-prediction counts (predicted passable and succeeded/failed; predicted hard and succeeded/failed; tied or unknown edges are not counted), bucketed by Japan-time date
  - `coverageByRole`: per role name, that day's last `coverageRadius` (observed share within the 10m radius) and `coverageReliableRadius` (the reliable share of it). "Current place = patrol place" is recorded as "patrol place" so the series does not split depending on where the bot currently is
- The radius limit defaults to 30m (hard cap 60m in code), but radius expansion and Second Life Maps lookup are not implemented yet: the current radius stays 10m and enabling `mapsLookup` sends nothing externally

### random-speech.json (random topics) and gestures.json

When things are quiet, the BOT brings up one topic from an RSS feed.
It does not post links into public chat; it only mentions the title
with a short line. If someone is interested and says
"{nickname} link please" (or 「リンクちょうだい」 in Japanese), the
link is shared then (for topics offered within the last 2 hours).
Topics are not repeated, and the BOT does not interrupt an ongoing
conversation. Turn it off with "{nickname} random message OFF".

Sources and message templates can be changed in the BOT folder's
`random-speech.json` (see `samples/random-speech_sample.en.json`). Edits are
picked up without a restart; without the file, defaults are used.

- `sources`: RSS sources per language (`name` / `url` / `weight`).
  A plain array applies to both languages
- `templates`: topic lines; `{title}`, `{link}` and `{source}` are
  substituted (the defaults deliberately omit `{link}`)
- `linkTemplates` / `linkNoneTemplates`: replies to link requests
- Default sources are Hatena Bookmark and Togetter for Japanese, and
  Hacker News and BBC World for English (Reddit RSS ended on
  2026-11-13, so it is not included)
- The source language follows the people around: if recent nearby
  chat is mostly English, topics come from the international sources
  in English; if mostly Japanese, from the Japanese sources. When
  nobody is around or it cannot be told, the `<language>` default
  is used
- The BOT fetches the URLs written here, so do not load untrusted
  config files. Non-http/https URLs and private-IP destinations are
  rejected

Gestures are configured in the BOT folder's `gestures.json` (see
`samples/gestures_sample.en.json`): `Reactions` maps keywords to gesture UUIDs,
`Random` lists gesture UUIDs played occasionally instead of a
random topic, and the optional `PraiseGesture` is the UUID of the
gesture played when the BOT is praised. When `PraiseGesture` is unset,
the all-zero UUID, or playback fails, the built-in jump-for-joy
animation is used instead. A gesture may itself send chat, so check
its contents before setting it. Replace the sample's all-zero UUID with your own gesture
UUIDs (right-clicking a gesture in inventory may offer copying its
UUID, depending on the viewer); with the zero UUID nothing plays.
Activate gestures in the viewer first. Edits are picked up without a
restart.

### dances.json (solo dance list)

The BOT folder's `dances.json` (see `samples/dances_sample.en.json`) lists solo
dance candidates. Each key is a song title (announced in chat when the
dance starts) and each value is a three-element array:

```json
{
  "Song title": ["dance item name in inventory", "chat command to start", "duration in milliseconds"]
}
```

- First: the dance item's name in the BOT's inventory. Currently it is
  looked up inside the `#LittlePierceDanceSet` folder (the sample is
  written for that set)
- Second: the command string said in local chat after attaching
- Third: how long to dance, as a millisecond string (`"240000"` = 4 min)

Without the file (or with an empty one) the BOT does not dance solo.
Edits are picked up without a restart.

## Conversation and actions

- Per-person conversation memory in
  `bots/<firstname>_<lastname>/memory/<UUID>.json`, summarized and folded
  after 24 turns, in the language of the conversation. Saying
  "forget me" (or 「関係を解消」) erases that person's memory. Saying
  "call me ○○" / "my name is pronounced ○○" teaches the BOT how to
  address you ("what do you call me?" checks, "forget what to call me"
  erases)
- Birthdays and Rez Days: if someone mentions their birthday in conversation
  ("my birthday is December 24"), only the month and day are kept in
  `memory/birthdays.json` (never the year, and the BOT never asks) and
  celebrated on the day. A birthday told in IM is celebrated
  only in IM, never revealed in local chat. Saying "forget my birthday"
  erases it. Rez Day (account creation date) month/day is read from the
  public profile and celebrated on the day. Each is celebrated once a year
  per person. If the day is nearly over (past 8pm in their local time)
  and they have not been celebrated yet, the BOT sends a congratulatory IM
  on its own: SL friends only while they are online (offline friends are
  skipped for that day), non-friends get the IM queued for their next
  login. This only applies to people who told the BOT their birthday, and
  to Rez Days of people the BOT has talked with
- Time zones: if someone mentions where they are in conversation
  ("I live in London", "I'm UTC+1", "it's late night here"), their time
  zone is kept in `memory/timezones.json` and birthday/Rez Day checks and
  time-of-day greetings follow their local time (Japan time when unknown;
  never guessed from language alone). City names use the table in the language files
  (`extract.cities` in `lang/*.json`) of standard-time offsets, so
  daylight saving time is not accounted for. The extraction patterns
  also live in the language files, so adding a language file enables
  pickup in that language.
  The BOT mentions what it remembered ("I remembered it as London, tell me
  if that's wrong"), so a correction is just saying it again. Saying
  "forget my timezone" erases it
- Natural actions: invited in local chat, the BOT may choose to act
  (sit on a dance pad, dance solo, wander, stand, stop, rest). Not in IM,
  and strong operations like teleport run only after confirmation; exit and patrol run only for the owner via IM, also after confirmation
- Fixed commands (prefix with the nickname, e.g. "{nickname} manual"):
  loiter, dance, rest, stand, stop, follow me, teleport, goto home,
  group, random message ON/OFF, patrol stop/resume, exit (owner only),
  and more. Many commands accept English; see the manual notecard
- Vague requests get one kind correction with the right phrasing,
  instead of pretending to comply
- SL environment (EEP) diagnostics: whenever the region changes, the BOT
  tries to fetch the region/parcel environment settings (sky, clouds,
  sun, day cycle) and logs an `environment: ...` line to the
  console/journal. `isDefault=True` means the place uses the default
  environment; `False` means a custom one is set. Failures log
  `result=timeout` / `result=error` with the reason. The raw environment
  OSD is never logged, only key names, counts, and a summary of
  cloud/sun-like numbers. A fetched environment is also used for an
  occasional remark about the sky (sunset, night sky, cloudy sky, ...)
  in local chat / voice, at most once every 3 hours; it never claims
  rain or snow is falling. When it fires, a `sky remark: ...` line
  logs the day-cycle phase, frame name, cloud value and classification
- If a conversation in local chat stalls for 5+ minutes while the other
  person is still nearby, the BOT gently offers one topic from that
  person's language pool (`topic.topics`), without quoting the
  conversation or memory

Message board, shared notes and blacklists (close friends only):

- Messages: "tell ○○: text", "leave a message for ○○: text" or
  "say hi to ○○" (Japanese: 「○○に伝えて：本文」) are held and delivered
  by IM next time the recipient talks to the BOT, exactly as written.
  The delivery note uses the recipient's language; the delivery
  confirmation uses the language the message was left in
- Shared notes: "shared note: text" / "tell everyone: text" registers
  one; "delete my shared notes" deletes your own
- Blacklists: "blacklist ○○", "unblacklist ○○", "show my blacklist".
  Replies come by IM only. Your messages and shared notes reach neither
  people on your blacklist nor people who blacklisted you

## Multiple BOTs and data folders

Multiple `<bot>` entries in `.settings.xml` run multiple BOTs at once.
Editing `.settings.xml` while running applies without a restart: adding
a `<bot>` logs that BOT in, removing one logs only that BOT out (its
data folder stays), changing one restarts only that BOT. Broken or
incomplete edits keep the current state and are logged.

When deploying a new build to a VM, do not swap folders by hand: use
`scripts/deploy-to-vm.sh <publish.tar.gz>`. It carries over `.settings.xml`
and the whole `bots/` folder, verifies the file list and memory count match
the previous install before starting (rolling back if not), and checks for
`Login success` and `patrol: config loaded` after start. The backup script
(`scripts/backup-from-vm.sh`) likewise refuses to prune old generations and
warns if a new archive shrank to less than half of the previous one.

Per-BOT data lives in `bots/<firstname>_<lastname>/` by default
(changeable with `<data_dir>`): `friends.json`, `patrol.json`,
`dances.json`, `prompt.txt` (system prompt, `{name}` substitution),
`examples.txt` (conversation examples), `notecard.txt` (manual),
`gestures.json`, `memory/`, `log/`. Missing files fall back to generic
defaults. Samples live in the `samples/` folder; English ones carry an `.en` suffix (`samples/prompt_sample.en.txt`,
`samples/friends_sample.en.json`, and so on); `--setup` in English places them
for you.

Placeholders in `prompt.txt` / `examples.txt`:

- `{name}`: the BOT's nickname (first one)
- `{first_person}`: first-person pronoun from `<first_person>`
- `{call_name}` / `{call_name_raw}`: how to address the other person /
  their raw name (`examples.txt` only)

## Please cheer us on in your language (adding a new language)

2ndbot currently speaks Japanese and English. But Second Life is full
of people who speak all kinds of languages, and we would love your
help: please make the files for your language and cheer this BOT on.
It does not have to be complete. A partial translation, or a machine
translation polished by a native speaker, is very welcome. Even just
telling us "this is how we would naturally say it" helps a lot.

### First, make `lang/xx.json` (required; this alone gets you far)

Copy `lang/en.json` (or `lang/ja.json`), rename it with your language
code (for example `lang/fr.json` for French) and translate the
contents. Missing keys fall back to Japanese, so a little at a time is
fine. The sections are:

| Section | Contents | Notes |
|---|---|---|
| `commands` | Command keyword arrays | Merged from every language, so you are adding your language's phrasings |
| `reply` | Canned replies (apology, manual offers, the `board_*` message-board replies, etc.) | Keep the `{0}` placeholders as they are |
| `board` | Message board / shared notes / blacklist patterns (regular expressions) | Must start with the `^` anchor. Capture the recipient as `(?<name>...)` and the text as `(?<body>...)`, with a strict separator (like a colon) between name and text. Patterns missing a required group or the anchor are disabled and logged. The `board` sections of the bundled `lang/ja.json` / `lang/en.json` are worked examples |
| `topic` | The `topics` pool for restarting a stalled conversation | Picked from the other person's language pool |
| `extract` | Patterns and tables that pick up birthdays / time zones from conversation | See below |
| `setup` | Setup wizard questions | The wizard's language choice is currently Japanese/English only, so this is for the future; translating it now still helps |

How to write the `extract` section:

- The array patterns are regular expressions. `birthdayMonthDay`:
  group 1=month, 2=day; `birthdayDayMonth`: 1=day, 2=month;
  `birthdayMonthNameDay`: 1=month name, 2=day;
  `birthdayDayMonthName`: 1=day, 2=month name. Only write the ones
  that match your language's word order
- You can also add `birthdayForget` / `timezoneForget` (how to ask to
  be forgotten), `birthdayToday` / `birthdayTomorrow`, and
  `birthdayExclude` / `timezoneExclude` (phrasings that must not be
  picked up, like someone else's birthday)
- The tables are `cities` (city name to UTC offset in minutes,
  standard time), `periods` (time-of-day word to representative hour)
  and `monthNames` (month name to month number). `{city}` in
  `cityResidence` and `{period}` in `periodPatterns` are replaced with
  table entries (`{period:min2}` only for words of 2+ characters)
- Broken or slow patterns count as no match and never stop the chat

Where to put it and how to use it:

- For your own BOT, just put `lang/xx.json` in the BOT folder (it
  overrides the bundled file). Commands, message-board patterns and
  extraction patterns merge across languages, so they work even if you
  do not select the language
- To make it the BOT's default language, write `<language>xx</language>`
  in `.settings.xml`
- To share it with everyone, send a pull request adding `lang/xx.json`
  to the repository

### The manual notecard in your language

- For the repository: `samples/notecard_sample.xx.txt` (translate
  `samples/notecard_sample.en.txt`, keeping `{name}` as it is)
- For your own BOT: write the BOT folder's `notecard.txt` in your
  language and it works today

To be honest, though: the manual language routing (handing out the
Japanese or English version based on the requester's language)
currently covers Japanese and English only. Handing out a new
language's version automatically needs a small code change in
`Commands/NotecardLanguage.cs`. A pull request with both the
translation and the code would make us happiest; if you send just the
file, we will think about the code side.

### Nice to have (optional)

- The sample set in your language:
  `samples/friends_sample.xx.json`, `samples/patrol_sample.xx.json`,
  `samples/dances_sample.xx.json`, `samples/prompt_sample.xx.txt`,
  `samples/examples_sample.xx.txt`, `samples/gestures_sample.xx.json`,
  `samples/random-speech_sample.xx.json`,
  `samples/security_sample.xx.json`, `samples/notecard_sample.xx.txt`.
  The setup wizard's language choice is currently Japanese/English
  only, so running setup in your language also needs a change in
  `SetupWizard.cs` (pull requests welcome there too). For your own
  BOT, writing `prompt.txt` / `examples.txt` and friends in your
  language in the BOT folder works today
- `README.xx.md`: a translation of this README

### What is still Japanese/English only in code

Honestly, some parts are beyond the language files: detecting the
speaker's language (Japanese vs. everything else), the greeting
examples for time of day, name declarations ("call me ○○" and
friends) and farewell detection are currently Japanese/English in
code. Even just opening an issue with examples from your language
("we would say it like this, please pick it up") is a big help toward
supporting it.

If someone talks to the BOT in your language and it takes their
message in your language, that has to be fun. We would be glad of
your support, in whatever measure is easy for you.

## Tests

Unit tests live in `tests/` (xUnit v3, run directly as an executable).
Make sure they pass before opening a PR; GitHub Actions runs the same
tests on PRs.

```bash
dotnet run --project tests/2ndbot.Tests.csproj -c Release -- -trait- "Category=Integration"
```

Environment-dependent integration tests are separated as
`Category=Integration` and excluded by the command above.

## Releasing

The Git tag `vX.Y.Z` is the version of record. Every display (startup log,
`--version`, the in-world version reply, and `{version}` in the manual) shows
the same string: a build exactly on a tag shows `2.1.8`, while a development
build ahead of the tag shows `2.1.8+16.ge4319b9` (tag + commits ahead + hash).
Please quote this string when asking for help.

To release, run the `release` workflow manually (Actions tab → release →
Run workflow). With no input it bumps the patch of the latest tag; specify
`X.Y.Z` in the `version` input only for larger changes. The workflow commits
the matching `<Version>` into `2ndbot.csproj` on a `release/vX.Y.Z` branch,
opens a pull request and merges it automatically (so the branch protection on
`main` stays in place), tags the merged commit, builds the Linux/Windows/mac
zips, and publishes them to Releases. If a run fails partway, running it again
resumes the same version instead of bumping to the next one. Pushing a tag by
hand does not release.

Building without Git history (e.g. from the Source code zip) shows the
`<Version>` from the csproj, which the release workflow keeps in sync with
the tag, so it matches the distributed zips.
