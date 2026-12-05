ALTER TABLE series_metadata ADD COLUMN staff_credits TEXT CHECK (staff_credits IS NULL OR json_valid(staff_credits));
