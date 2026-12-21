# Своя игра — game module v2

## Pack structure

A content pack contains 1–5 regular rounds. Each round contains 1–7 categories; each category contains 1–10 questions. An optional final round contains one topic and one question. Older v1 packs with a top-level `categories` array remain readable as a single round.

Each question has a point value, mechanic type, prompt, answer, optional explanation, media shown with the prompt, and media shown after the answer is revealed. Media binaries are never embedded in content; the shared media platform owns upload, storage, MIME validation and playback URLs. Packs store asset IDs only.

## Question mechanics

- **Button** — contestants race to buzz; the first accepted player answers. A wrong answer can lock that player out and reopen the buzzer.
- **Wager** — contestants raise bids from the question's base value up to their available all-in cap. The host closes bidding; the highest bidder answers and wins or loses the wager.
- **Secret** — a designated contestant receives the secret and privately passes it to another contestant, who answers.
- **Everyone** — every contestant submits an answer from their own controller. Answers are private from other contestants; only the host receives the submissions for grading.
- **Everyone + wager** — every contestant privately submits an answer and a wager. The host grades each answer independently; the wager determines the score change.

For everyone-answer questions, submitted answer text is visible only to the host. A player receives only their own submission status. The host can grade submissions one by one; the round advances after all submissions are graded. For secret questions, the topic, value, prompt and media are hidden from contestants until the recipient receives the hand-off; other contestants do not see the prompt.

## Roles and devices

- Platform Host controls the board, closes auctions, reveals answers and grades submissions.
- Contestants use phones/tablets as controllers.
- Big Screen displays the board, question, public media, countdown and scoreboard.
- The answer key and reveal media are withheld from contestants until the reveal phase.
- The host remains a presenter, not a contestant, in the current setup.

## Session and state machine

The server owns the active round, used cells, auction leader and wager, secret hand-off, private submissions, answer grading, timers and scoring. The state machine includes board, buzzing, bidding, secret-passing, answering, all-answering, review and completed phases.

Timers use server receipt time. Commands are idempotent through the platform command envelope and are authorized by room role. Viewer projections omit the answer key and answer media until reveal. Player projections never include other contestants' submitted answer text.

## Scoring

- Button, secret and everyone questions use the question's base value.
- Auction questions use the winning bid.
- Everyone + wager questions use each contestant's own wager.
- The existing wrong-answer penalty setting applies to incorrect answers and timeouts.
- A contestant's all-in cap is at least the question's base value and otherwise their current score.

## Studio UX

The editor starts with one round, one category and one question. Round tabs sit above category tabs; question cards use compact fields and a mechanic selector. The optional final round is a single-topic, single-question block. Question and reveal media use the shared modal media library with type filters.

## Compatibility

The game keeps content type ID `jeopardy.board` and schema version 1. The reader and validator accept legacy packs with top-level categories and normalize them to a single round.
