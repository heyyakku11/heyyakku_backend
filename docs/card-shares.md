# Card share tracking

Tracks whether the owner shares a card, through which app, and how many times. One row per card: every poll, every
made check (weekly check or fun card) and every personality card.

## Table `card_shares`

All columns are `NOT NULL`.

| Column | Type | Notes |
| --- | --- | --- |
| `share_code` | `varchar(10)` | Primary key. Foreign key to `share_codes(code)`, cascade delete. |
| `user_id` | `uuid` | The card's owner. Foreign key to `users`, cascade delete. |
| `card_id` | `uuid` | The poll id, the made check's (`user_checks`) id or the personality card id, by `card_type`. No foreign key (it points at three tables). |
| `card_type` | `varchar(20)` | `POLL`, `CHECK`, `FUNCARD` or `PERSONALITY`. |
| `instagram`, `whatsapp`, `facebook`, `snapchat` | `integer` | Default 0, never negative. How many times the card was shared through that app. |
| `updated_at` | `timestamptz` | Default `now()`; set on every counted share. |

`(card_type, card_id)` is unique, so a card has one row. Deleting a card removes its `share_codes` row and, with it,
its `card_shares` row.

### When the row is created

The row is saved in the same `SaveChanges` as the card's `share_codes` row, with all counters at 0:

- a poll: `PollRepository.AddAsync`;
- a made check or fun card: `CheckRepository.TryAddUserCheckAsync`;
- a personality card: `UserRepository.AddAsync`, so it exists from signup.

Migration `AddCardShares` creates a zeroed row for every card that already existed.

## Endpoint

`POST /api/v1/card-shares/track`, Bearer JWT required, rate limited (60 per user per minute, policy `card-share-write`).

```json
{ "shareCode": "abc123", "shareRoute": 1 }
```

`shareCode` is the code the card already carries in its responses (it is unique across all card types, so the app does
not send a card type). `shareRoute` is the app:

| `shareRoute` | App |
| --- | --- |
| 0 | instagram |
| 1 | whatsapp |
| 2 | snapchat |
| 3 | facebook |

These numbers are part of the API and are never renumbered.

Success (`200`) adds 1 to that app's counter and returns the card's counters after the share:

```json
{
  "shareCode": "abc123",
  "cardType": "poll",
  "instagram": 0, "whatsapp": 3, "snapchat": 1, "facebook": 0,
  "updatedAt": "2026-12-01T06:30:00Z"
}
```

| Status | When |
| --- | --- |
| `400` | `shareCode` missing, blank or longer than a share code; `shareRoute` missing or not 0 to 3. |
| `401` | No or invalid token. |
| `404` | The code does not exist, or the card belongs to someone else. Both look the same. |

Only the owner's shares count: the update is `WHERE share_code = @code AND user_id = @caller`.

The counter is one atomic `UPDATE ... SET counter = counter + 1`, so shares made at the same moment are all counted.
Call it once per share the user completes; every call counts, there is no de-duplication.

## Reading the numbers

```sql
-- Cards that were shared at least once, and where.
SELECT card_type, count(*) AS cards, sum(instagram) AS instagram, sum(whatsapp) AS whatsapp,
       sum(snapchat) AS snapchat, sum(facebook) AS facebook
FROM card_shares
WHERE instagram + whatsapp + snapchat + facebook > 0
GROUP BY card_type;
```

## Sharing activates a made card

A made check (`user_checks`) or fun card (`user_fun_cards`) starts as a draft (`status` DRAFT, no expiry) and its owner
can still change their own answer (`PUT /checks/mine/{id}/answer`, `PUT /fun-cards/mine/{id}/answer`) while the status is
Draft, Created or Registered. The owner's first counted share (`POST /api/v1/card-shares/track`) moves it to Active in the
same request: the answer is locked (further edits return 409), others can now answer it, and its 24 hour expiry starts.
The update is one conditional `UPDATE ... WHERE status IN (draft)`, so later shares change nothing.
