-- ============================================================================
-- Lock down direct database access with the public (publishable) key.
--
-- RUN THIS ONLY AFTER the API uses a SECRET key (sb_secret_...), otherwise the
-- API itself is locked out too:
--   1. Supabase dashboard > Project Settings > API Keys > create a secret key.
--   2. fly secrets set Supabase__Key=sb_secret_... -a chatapptest
--      (and put the same key in ChatAppTest/appsettings.json for local runs)
--   3. Check the app still works, then run this script in the SQL Editor.
--
-- After this:
--   * Only the API (secret key, bypasses RLS) can write anything.
--   * The browser / bridge (publishable key) can only READ messages and
--     online_users, which Realtime needs. Nobody can insert a fake message
--     "from you" straight into Supabase anymore.
--   * User (password hashes, refresh tokens) and webhook tables (tokens,
--     secrets) are no longer readable with the public key at all.
-- ============================================================================

-- 1. Turn RLS on for every table the app uses.
alter table if exists public.messages          enable row level security;
alter table if exists public.online_users      enable row level security;
alter table if exists public."User"            enable row level security;
alter table if exists public.incoming_webhooks enable row level security;
alter table if exists public.outgoing_webhooks enable row level security;

-- 2. Remove every existing policy on those tables (whatever they were called),
--    so no old "allow insert for anon" policy survives.
do $$
declare p record;
begin
  for p in
    select policyname, tablename
    from pg_policies
    where schemaname = 'public'
      and tablename in ('messages', 'online_users', 'User', 'incoming_webhooks', 'outgoing_webhooks')
  loop
    execute format('drop policy %I on public.%I', p.policyname, p.tablename);
  end loop;
end $$;

-- 3. Read-only access for the public key, only where Realtime needs it.
create policy "public read messages (realtime)"
  on public.messages for select
  to anon, authenticated
  using (true);

create policy "public read online users (realtime)"
  on public.online_users for select
  to anon, authenticated
  using (true);

-- No other policies: with RLS on and no policy, the public key can't read or
-- write User, incoming_webhooks or outgoing_webhooks, and can't insert,
-- update or delete in messages or online_users.

-- 4. Check the result: you should see exactly the two SELECT policies above.
select tablename, policyname, cmd, roles
from pg_policies
where schemaname = 'public'
order by tablename, policyname;
