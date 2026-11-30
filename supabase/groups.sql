-- ============================================================================
-- Group chats: rooms + members.
-- A group's chat room id is "group-{rooms.id}", e.g. group-12.
-- Run once in the Supabase SQL Editor (after lockdown.sql).
-- Only the API (secret key) touches these tables; the public key gets nothing.
-- ============================================================================

create table if not exists public.rooms (
    id          bigint generated always as identity primary key,
    name        text        not null check (char_length(name) between 1 and 60),
    created_by  int         not null references public."User"(id) on delete cascade,
    created_at  timestamptz not null default now()
);

create table if not exists public.room_members (
    room_id    bigint      not null references public.rooms(id) on delete cascade,
    user_id    int         not null references public."User"(id) on delete cascade,
    added_by   int         references public."User"(id) on delete set null,
    joined_at  timestamptz not null default now(),
    primary key (room_id, user_id)
);

-- "Which groups am I in?" is the most common query.
create index if not exists room_members_user_id_idx on public.room_members(user_id);

-- RLS on with no policies: invisible to the publishable key, the API bypasses RLS.
alter table public.rooms        enable row level security;
alter table public.room_members enable row level security;
