using StripWolf.Formats.Catalogues;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Migrations;

/// <summary>
/// The initial schema (see docs/data-layer.md for the design). Until the first release this migration is edited in place; from
/// then on every schema change is a new numbered migration.
/// </summary>
internal static class M0001Initial
{
    public static readonly Migration Migration = new(1, "initial", """
        CREATE TABLE meta (
            key TEXT PRIMARY KEY NOT NULL,
            value TEXT NOT NULL
        ) WITHOUT ROWID;

        CREATE TABLE library (
            id TEXT PRIMARY KEY NOT NULL,
            name TEXT NOT NULL,
            root TEXT NOT NULL,
            import_comicinfo_book INTEGER NOT NULL DEFAULT 1,
            import_comicinfo_series INTEGER NOT NULL DEFAULT 1,
            import_comicinfo_collection INTEGER NOT NULL DEFAULT 1,
            import_comicinfo_readlist INTEGER NOT NULL DEFAULT 1,
            import_comicinfo_series_append_volume INTEGER NOT NULL DEFAULT 1,
            import_epub_book INTEGER NOT NULL DEFAULT 1,
            import_epub_series INTEGER NOT NULL DEFAULT 1,
            import_mylar_series INTEGER NOT NULL DEFAULT 1,
            import_local_artwork INTEGER NOT NULL DEFAULT 1,
            import_barcode_isbn INTEGER NOT NULL DEFAULT 1,
            -- 1: books with an ISBN get empty metadata filled from online catalogues (docs/isbn-lookup.md); off by default: it sends ISBNs out
            lookup_isbn_metadata INTEGER NOT NULL DEFAULT 0,
            -- 1: books without an ISBN after the barcode search get the one on their imprint page, read by OCR (docs/ocr.md); off by
            -- default: it costs processor time and memory
            import_ocr_isbn INTEGER NOT NULL DEFAULT 0,
            -- books a scan reads from disk at the same time (the whole-file read per book); 0: the server setting ScanDiskReads
            scan_disk_reads INTEGER NOT NULL DEFAULT 0,
            -- books a scan analyzes at the same time; 0: the server setting ScanWorkers
            scan_workers INTEGER NOT NULL DEFAULT 0,
            -- size of each read of a scan's whole-file read in KiB; 0: the server setting ScanReadKilobytes
            scan_read_kilobytes INTEGER NOT NULL DEFAULT 0,
            -- order of the library's background work against other libraries: 1 high, 0 normal, -1 low
            background_priority INTEGER NOT NULL DEFAULT 0,
            -- 1: the server writes the books' details into their files by itself (docs/comicinfo.md, "Writing details into the files");
            -- off by default: it changes the comic files
            write_details_to_files INTEGER NOT NULL DEFAULT 0,
            -- 1: books without an ISBN or UPC after the barcode and OCR searches get one from a sure match of a catalogue search by
            -- their title (docs/isbn-lookup.md, "Matching by title"); off by default: it sends titles out
            match_isbn_by_title INTEGER NOT NULL DEFAULT 0,
            scan_force_modified_time INTEGER NOT NULL DEFAULT 0,
            scan_interval TEXT NOT NULL DEFAULT 'EVERY_6H',
            scan_on_startup INTEGER NOT NULL DEFAULT 0,
            scan_cbx INTEGER NOT NULL DEFAULT 1,
            scan_pdf INTEGER NOT NULL DEFAULT 1,
            scan_epub INTEGER NOT NULL DEFAULT 1,
            scan_directory_exclusions TEXT NOT NULL DEFAULT '[]',
            repair_extensions INTEGER NOT NULL DEFAULT 0,
            convert_to_cbz INTEGER NOT NULL DEFAULT 0,
            empty_trash_after_scan INTEGER NOT NULL DEFAULT 0,
            series_cover TEXT NOT NULL DEFAULT 'FIRST',
            hash_files INTEGER NOT NULL DEFAULT 1,
            hash_pages INTEGER NOT NULL DEFAULT 0,
            hash_koreader INTEGER NOT NULL DEFAULT 0,
            analyze_dimensions INTEGER NOT NULL DEFAULT 1,
            oneshots_directory TEXT NULL,
            -- 1: the server may store uploaded files under the root (a "write catalogue"); 0: read-only, the server never writes there
            writable INTEGER NOT NULL DEFAULT 0,
            -- the library's write folder (absolute, outside every root): uploads and the CBZs of convert_to_cbz go there instead of
            -- the root; its books belong to this library (LibraryRoots.WriteFolder); convert_text_books: text PDFs are converted too
            write_path TEXT NULL,
            convert_text_books INTEGER NOT NULL DEFAULT 0,
            -- 0: text books (TEXT PDFs and EPUBs) are kept out of the catalogue and listed as ignored files; 1: listed like comics
            include_text_books INTEGER NOT NULL DEFAULT 0,
            -- 1: solid RAR and 7z archives are converted to CBZ too (like PDFs and comic EPUBs: into the write folder, else ahead of time
            -- into the converted cache with StripWolf:ConvertOnScan)
            convert_solid_archives INTEGER NOT NULL DEFAULT 1,
            -- 1: the other RAR, 7z and TAR archives are converted too, with convert_to_cbz into the write folder only
            convert_archives INTEGER NOT NULL DEFAULT 0,
            -- 1: the server watches the root for changes and scans the changed folders after watch_settle_seconds without a change
            watch_for_changes INTEGER NOT NULL DEFAULT 1,
            watch_settle_seconds INTEGER NOT NULL DEFAULT 60,
            -- JSON array of the languages file names are written in (ISO 639-1 codes, see NamingLanguages); empty: "fits most"
            naming_languages TEXT NOT NULL DEFAULT '[]',
            -- JSON object of what the folders stand for (docs/folder-structure.md, FolderRulesJson); empty: every folder with books is a series
            folder_rules TEXT NOT NULL DEFAULT '',
            -- where series have their folders (docs/folder-structure.md, "Arranging the files"): NONE, SERIES or AUTHOR_SERIES
            folder_target TEXT NOT NULL DEFAULT 'NONE',
            -- end of the last completed scan (the "last seen" of the files on the ignored files list)
            last_scan_date TEXT NULL,
            unavailable_date TEXT NULL,
            created_date TEXT NOT NULL,
            last_modified_date TEXT NOT NULL
        );

        CREATE TABLE series (
            id TEXT PRIMARY KEY NOT NULL,
            library_id TEXT NOT NULL REFERENCES library (id) ON DELETE CASCADE,
            name TEXT NOT NULL,
            url TEXT NOT NULL,
            file_last_modified TEXT NOT NULL,
            book_count INTEGER NOT NULL DEFAULT 0,
            oneshot INTEGER NOT NULL DEFAULT 0,
            -- the title read from the folder and its books' file names (BookNameParser, SeriesNameChooser); the metadata title
            -- follows it while that title is neither locked nor set from a file (ComicInfo)
            file_title TEXT NULL,
            -- the folder the series lies in, relative to the library folder, '/' separated ('' at the top), and the person its author
            -- folder is named after (library.folder_rules): the writer of its books without one (BookCreditSql)
            folder TEXT NOT NULL DEFAULT '',
            folder_author TEXT NULL,
            -- 1: every book of the series is an ignored file (book.ignored_reason): the series is not part of the catalogue
            ignored INTEGER NOT NULL DEFAULT 0,
            deleted_date TEXT NULL,
            created_date TEXT NOT NULL,
            last_modified_date TEXT NOT NULL
        );
        CREATE UNIQUE INDEX ux_series_library_url ON series (library_id, url);
        CREATE INDEX ix_series_folder_author ON series (folder_author) WHERE folder_author IS NOT NULL;
        CREATE INDEX ix_series_created ON series (created_date);
        CREATE INDEX ix_series_last_modified ON series (last_modified_date);

        -- metadata of a series, plus the aggregation of its books' metadata (Komga's book_metadata_aggregation) in books_* columns
        CREATE TABLE series_metadata (
            series_id TEXT PRIMARY KEY NOT NULL REFERENCES series (id) ON DELETE CASCADE,
            status TEXT NOT NULL DEFAULT 'ONGOING',
            status_lock INTEGER NOT NULL DEFAULT 0,
            title TEXT NOT NULL,
            title_key TEXT NOT NULL,
            title_lock INTEGER NOT NULL DEFAULT 0,
            title_sort TEXT NOT NULL,
            title_sort_key TEXT NOT NULL,
            title_sort_lock INTEGER NOT NULL DEFAULT 0,
            summary TEXT NOT NULL DEFAULT '',
            summary_lock INTEGER NOT NULL DEFAULT 0,
            reading_direction TEXT NULL,
            reading_direction_lock INTEGER NOT NULL DEFAULT 0,
            publisher TEXT NOT NULL DEFAULT '',
            publisher_lock INTEGER NOT NULL DEFAULT 0,
            age_rating INTEGER NULL,
            age_rating_lock INTEGER NOT NULL DEFAULT 0,
            language TEXT NOT NULL DEFAULT '',
            language_lock INTEGER NOT NULL DEFAULT 0,
            genres_lock INTEGER NOT NULL DEFAULT 0,
            tags_lock INTEGER NOT NULL DEFAULT 0,
            total_book_count INTEGER NULL,
            total_book_count_lock INTEGER NOT NULL DEFAULT 0,
            sharing_labels_lock INTEGER NOT NULL DEFAULT 0,
            links_lock INTEGER NOT NULL DEFAULT 0,
            alternate_titles_lock INTEGER NOT NULL DEFAULT 0,
            books_release_date TEXT NULL,
            books_summary TEXT NOT NULL DEFAULT '',
            books_summary_number TEXT NOT NULL DEFAULT '',
            books_created_date TEXT NOT NULL,
            books_last_modified_date TEXT NOT NULL,
            created_date TEXT NOT NULL,
            last_modified_date TEXT NOT NULL
        );
        CREATE INDEX ix_series_metadata_title_sort ON series_metadata (title_sort_key, series_id);
        CREATE INDEX ix_series_metadata_release ON series_metadata (books_release_date);

        CREATE TABLE series_genre (
            series_id TEXT NOT NULL REFERENCES series (id) ON DELETE CASCADE,
            genre TEXT NOT NULL COLLATE NOCASE,
            PRIMARY KEY (series_id, genre)
        ) WITHOUT ROWID;
        CREATE INDEX ix_series_genre_genre ON series_genre (genre, series_id);

        CREATE TABLE series_tag (
            series_id TEXT NOT NULL REFERENCES series (id) ON DELETE CASCADE,
            tag TEXT NOT NULL COLLATE NOCASE,
            PRIMARY KEY (series_id, tag)
        ) WITHOUT ROWID;
        CREATE INDEX ix_series_tag_tag ON series_tag (tag, series_id);

        CREATE TABLE series_sharing_label (
            series_id TEXT NOT NULL REFERENCES series (id) ON DELETE CASCADE,
            label TEXT NOT NULL COLLATE NOCASE,
            PRIMARY KEY (series_id, label)
        ) WITHOUT ROWID;
        CREATE INDEX ix_series_sharing_label_label ON series_sharing_label (label, series_id);

        CREATE TABLE series_link (
            series_id TEXT NOT NULL REFERENCES series (id) ON DELETE CASCADE,
            position INTEGER NOT NULL,
            label TEXT NOT NULL,
            url TEXT NOT NULL,
            PRIMARY KEY (series_id, position)
        ) WITHOUT ROWID;

        CREATE TABLE series_alternate_title (
            series_id TEXT NOT NULL REFERENCES series (id) ON DELETE CASCADE,
            position INTEGER NOT NULL,
            label TEXT NOT NULL,
            title TEXT NOT NULL,
            PRIMARY KEY (series_id, position)
        ) WITHOUT ROWID;

        -- aggregated authors and tags of a series' books
        CREATE TABLE series_books_author (
            series_id TEXT NOT NULL REFERENCES series (id) ON DELETE CASCADE,
            position INTEGER NOT NULL,
            name TEXT NOT NULL COLLATE NOCASE,
            role TEXT NOT NULL COLLATE NOCASE,
            PRIMARY KEY (series_id, position)
        ) WITHOUT ROWID;
        CREATE INDEX ix_series_books_author_name ON series_books_author (name, role, series_id);

        CREATE TABLE series_books_tag (
            series_id TEXT NOT NULL REFERENCES series (id) ON DELETE CASCADE,
            tag TEXT NOT NULL COLLATE NOCASE,
            PRIMARY KEY (series_id, tag)
        ) WITHOUT ROWID;
        CREATE INDEX ix_series_books_tag_tag ON series_books_tag (tag, series_id);

        CREATE TABLE book (
            id TEXT PRIMARY KEY NOT NULL,
            -- a small number for the book in tables with many rows per book (media_page): the 13-character id would be repeated in each
            book_key INTEGER NULL,
            series_id TEXT NOT NULL REFERENCES series (id) ON DELETE CASCADE,
            library_id TEXT NOT NULL REFERENCES library (id) ON DELETE CASCADE,
            name TEXT NOT NULL,
            url TEXT NOT NULL,
            number INTEGER NOT NULL DEFAULT 0,
            file_size INTEGER NOT NULL DEFAULT 0,
            file_last_modified TEXT NOT NULL,
            file_hash TEXT NOT NULL DEFAULT '',
            oneshot INTEGER NOT NULL DEFAULT 0,
            -- what the file name says (BookNameParser): title, number as written and as a value; the book order and the metadata
            -- title and number follow them unless locked or set from the file (ComicInfo)
            file_title TEXT NULL,
            file_number TEXT NULL,
            file_number_sort REAL NULL,
            deleted_date TEXT NULL,
            -- uploads: who stored the file through the API and when (null for files found by the scanner)
            uploaded_by TEXT NULL REFERENCES "user" (id) ON DELETE SET NULL,
            uploaded_date TEXT NULL,
            -- an upload that replaces a book: the original is hidden while this book is not deleted
            supersedes_book_id TEXT NULL REFERENCES book (id) ON DELETE SET NULL,
            -- the CBZ the server made from this PDF/EPUB/solid archive (library option convertToCbz), stored in the library's
            -- .stripwolf-converted folder and served for this book, and the file state it was made from (size:modification time),
            -- so a rescan converts again only when the file changed; its size in bytes (what clients see as the book's size and the
            -- default download while it is the CBZ of the current file)
            converted_file TEXT NULL,
            converted_source_stamp TEXT NULL,
            converted_file_size INTEGER NULL,
            -- the stored CBZ is a smaller copy an admin asked for ("Make smaller"), not a library conversion
            converted_smaller INTEGER NOT NULL DEFAULT 0,
            -- the server is about to delete the original: the stored CBZ takes its place, also when the server stops in between
            converted_replaces INTEGER NOT NULL DEFAULT 0,
            -- not NULL: the file is not part of the catalogue (an ignored file): TEXT_BOOK (a text PDF/EPUB) or
            -- IGNORED_BY_ADMIN; maintained by Sql/IgnoreSql.cs from the media, the library and file_override
            ignored_reason TEXT NULL,
            created_date TEXT NOT NULL,
            last_modified_date TEXT NOT NULL
        );
        CREATE INDEX ix_book_ignored ON book (library_id, ignored_reason) WHERE ignored_reason IS NOT NULL;
        CREATE INDEX ix_book_supersedes ON book (supersedes_book_id) WHERE supersedes_book_id IS NOT NULL;
        CREATE INDEX ix_book_uploaded_by ON book (uploaded_by) WHERE uploaded_by IS NOT NULL;
        CREATE INDEX ix_book_converted_file ON book (converted_file) WHERE converted_file IS NOT NULL;
        CREATE UNIQUE INDEX ux_book_library_url ON book (library_id, url);
        CREATE INDEX ix_book_series ON book (series_id, number);
        CREATE INDEX ix_book_created ON book (created_date);
        CREATE INDEX ix_book_last_modified ON book (last_modified_date);
        -- identical files (duplicates): covers the grouping by hash of the books not in the trash
        CREATE INDEX ix_book_file_hash ON book (file_hash, deleted_date) WHERE file_hash <> '';
        -- a new path whose file has the size and time of a book whose file is gone is that book, moved or renamed, also from
        -- another library (ScanSeriesAsync)
        CREATE INDEX ix_book_size_time ON book (file_size, file_last_modified);

        CREATE TABLE book_metadata (
            book_id TEXT PRIMARY KEY NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            title TEXT NOT NULL,
            title_key TEXT NOT NULL,
            title_lock INTEGER NOT NULL DEFAULT 0,
            summary TEXT NOT NULL DEFAULT '',
            summary_lock INTEGER NOT NULL DEFAULT 0,
            number TEXT NOT NULL DEFAULT '',
            number_lock INTEGER NOT NULL DEFAULT 0,
            number_sort REAL NOT NULL DEFAULT 0,
            number_sort_lock INTEGER NOT NULL DEFAULT 0,
            -- 0: number/number_sort are the position in the series (renumbered on rescans), 1: imported from the file's metadata
            number_source INTEGER NOT NULL DEFAULT 0,
            release_date TEXT NULL,
            release_date_lock INTEGER NOT NULL DEFAULT 0,
            authors_lock INTEGER NOT NULL DEFAULT 0,
            tags_lock INTEGER NOT NULL DEFAULT 0,
            isbn TEXT NOT NULL DEFAULT '',
            isbn_lock INTEGER NOT NULL DEFAULT 0,
            -- where the ISBN came from: COMICINFO (the file's ComicInfo.xml GTIN or EPUB metadata), BARCODE (read from the last
            -- page), USER (edited); '' without an ISBN
            isbn_source TEXT NOT NULL DEFAULT '',
            links_lock INTEGER NOT NULL DEFAULT 0,
            -- StripWolf: the book's own reading direction (Komga names), from its file (ComicInfo Manga, EPUB page-progression-direction)
            -- or edited; NULL: the series' direction applies
            reading_direction TEXT NULL,
            reading_direction_lock INTEGER NOT NULL DEFAULT 0,
            -- StripWolf: the book's own publisher (ComicInfo Publisher, a catalogue, or edited); '': the series' publisher applies
            publisher TEXT NOT NULL DEFAULT '',
            publisher_lock INTEGER NOT NULL DEFAULT 0,
            created_date TEXT NOT NULL,
            last_modified_date TEXT NOT NULL
        );
        CREATE INDEX ix_book_metadata_release ON book_metadata (release_date);
        CREATE INDEX ix_book_metadata_title ON book_metadata (title_key);
        -- books with the same ISBN (duplicates)
        CREATE INDEX ix_book_metadata_isbn ON book_metadata (isbn) WHERE isbn <> '';

        -- the barcode scan of a book's last page (library option importBarcodeIsbn, docs/architecture.md, "Barcodes"): the file state it
        -- scanned (size, modification time) and the reader version; scanned again only when the file changed, or when nothing was found
        -- and the reader is newer. result: FOUND (code holds the EAN-13: an ISBN or another GTIN), NONE, FAILED (the page could not be read).
        -- unread_page: the page that shows a barcode the reader could not read; the OCR reads its digits (docs/ocr.md)
        CREATE TABLE book_barcode (
            book_id TEXT PRIMARY KEY NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            file_size INTEGER NOT NULL,
            file_last_modified TEXT NOT NULL,
            reader_version INTEGER NOT NULL,
            result TEXT NOT NULL,
            code TEXT NULL,
            page INTEGER NOT NULL,
            scanned_date TEXT NOT NULL,
            unread_page INTEGER NULL
        ) WITHOUT ROWID;

        -- answers of online catalogues per ISBN (docs/isbn-lookup.md), shared by every book with that ISBN. result: FOUND (record holds
        -- the normalized record as JSON), NONE (the catalogue does not know the ISBN), FAILED (it could not be asked: retried later)
        CREATE TABLE isbn_lookup (
            isbn TEXT NOT NULL,
            source TEXT NOT NULL,
            result TEXT NOT NULL,
            record TEXT NULL,
            looked_up_date TEXT NOT NULL,
            PRIMARY KEY (isbn, source)
        ) WITHOUT ROWID;

        -- the lookup of a book's ISBN: which ISBN, the result (APPLIED: a catalogue knew it, fields lists what was filled, possibly
        -- nothing; NONE: no catalogue knew it; FAILED: a catalogue could not be asked) and when; a book is looked up again when its
        -- ISBN changes, after a failure or, without a result, after StripWolf:IsbnLookup:NotFoundRetryDays
        CREATE TABLE book_isbn_lookup (
            book_id TEXT PRIMARY KEY NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            isbn TEXT NOT NULL,
            result TEXT NOT NULL,
            fields TEXT NOT NULL DEFAULT '',
            looked_up_date TEXT NOT NULL
        ) WITHOUT ROWID;

        CREATE TABLE book_author (
            book_id TEXT NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            position INTEGER NOT NULL,
            name TEXT NOT NULL COLLATE NOCASE,
            role TEXT NOT NULL COLLATE NOCASE,
            PRIMARY KEY (book_id, position)
        ) WITHOUT ROWID;
        CREATE INDEX ix_book_author_name ON book_author (name, role, book_id);

        -- ComicInfo.xml values beyond Komga's book metadata (read-only, replaced on every analysis/metadata refresh);
        -- a row exists only for books whose file had a ComicInfo.xml (docs/comicinfo.md)
        CREATE TABLE book_comicinfo (
            book_id TEXT PRIMARY KEY NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            series TEXT NULL,
            volume INTEGER NULL,
            count INTEGER NULL,
            alternate_series TEXT NULL,
            alternate_number TEXT NULL,
            alternate_count INTEGER NULL,
            story_arc TEXT NULL,
            story_arc_number TEXT NULL,
            series_group TEXT NULL,
            imprint TEXT NULL,
            format TEXT NULL,
            notes TEXT NULL,
            scan_information TEXT NULL,
            review TEXT NULL,
            community_rating REAL NULL,
            black_and_white TEXT NULL,
            manga TEXT NULL,
            age_rating TEXT NULL,
            language_iso TEXT NULL,
            gtin TEXT NULL,
            main_character_or_team TEXT NULL,
            page_count INTEGER NULL,
            created_date TEXT NOT NULL,
            last_modified_date TEXT NOT NULL
        );

        -- ComicInfo Characters, Teams, Locations (filterable: search conditions character, team, location)
        CREATE TABLE book_character (
            book_id TEXT NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            position INTEGER NOT NULL,
            name TEXT NOT NULL COLLATE NOCASE,
            PRIMARY KEY (book_id, position)
        ) WITHOUT ROWID;
        CREATE INDEX ix_book_character_name ON book_character (name, book_id);

        CREATE TABLE book_team (
            book_id TEXT NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            position INTEGER NOT NULL,
            name TEXT NOT NULL COLLATE NOCASE,
            PRIMARY KEY (book_id, position)
        ) WITHOUT ROWID;
        CREATE INDEX ix_book_team_name ON book_team (name, book_id);

        CREATE TABLE book_location (
            book_id TEXT NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            position INTEGER NOT NULL,
            name TEXT NOT NULL COLLATE NOCASE,
            PRIMARY KEY (book_id, position)
        ) WITHOUT ROWID;
        CREATE INDEX ix_book_location_name ON book_location (name, book_id);

        CREATE TABLE book_tag (
            book_id TEXT NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            tag TEXT NOT NULL COLLATE NOCASE,
            PRIMARY KEY (book_id, tag)
        ) WITHOUT ROWID;
        CREATE INDEX ix_book_tag_tag ON book_tag (tag, book_id);

        CREATE TABLE book_link (
            book_id TEXT NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            position INTEGER NOT NULL,
            label TEXT NOT NULL,
            url TEXT NOT NULL,
            PRIMARY KEY (book_id, position)
        ) WITHOUT ROWID;

        CREATE TABLE media (
            book_id TEXT PRIMARY KEY NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            status TEXT NOT NULL DEFAULT 'UNKNOWN',
            media_type TEXT NOT NULL DEFAULT '',
            page_count INTEGER NOT NULL DEFAULT 0,
            comment TEXT NOT NULL DEFAULT '',
            -- what exactly went wrong for an admin (exception, failed pages and why); StripWolf only, never in the Komga API
            comment_detail TEXT NULL,
            -- PDFs: JSON of the pages sampled to decide content_kind and what each looked like (why a file needs a look); StripWolf only
            content_samples TEXT NULL,
            epub_divina_compatible INTEGER NOT NULL DEFAULT 0,
            epub_is_kepub INTEGER NOT NULL DEFAULT 0,
            -- PDF and EPUB: COMIC (image pages), TEXT (a text book), UNKNOWN; NULL for comic archives
            content_kind TEXT NULL,
            -- 1: a solid RAR or 7z archive (a page needs every entry before it decompressed), converted to CBZ like PDFs
            solid INTEGER NOT NULL DEFAULT 0,
            -- 1: the pages' crc32 were read from the archive's entry list (by the analysis, or by the repeated-pages task for books
            -- analyzed before it existed); also 1 when the format declares none (TAR, ACBF, PDF)
            page_crcs INTEGER NOT NULL DEFAULT 0,
            -- 1: the panels of the book's ACBF document were read into page_panel (by the analysis, or by the panel task for books
            -- analyzed before panels were kept); also 1 for formats without ACBF
            panels_read INTEGER NOT NULL DEFAULT 0,
            created_date TEXT NOT NULL,
            last_modified_date TEXT NOT NULL
        );
        CREATE INDEX ix_media_status ON media (status) WHERE status <> 'READY';
        CREATE INDEX ix_media_content_kind ON media (content_kind) WHERE content_kind IS NOT NULL;

        """ + MediaPageSql + """

        CREATE TABLE "user" (
            id TEXT PRIMARY KEY NOT NULL,
            email TEXT NOT NULL COLLATE NOCASE UNIQUE,
            password TEXT NOT NULL,
            shared_all_libraries INTEGER NOT NULL DEFAULT 1,
            age_restriction INTEGER NULL,
            age_restriction_mode TEXT NULL,
            -- browser session tokens embed (a MAC of) it: rotating it signs the user out everywhere
            security_stamp TEXT NOT NULL DEFAULT '',
            created_date TEXT NOT NULL,
            last_modified_date TEXT NOT NULL
        );

        CREATE TABLE user_role (
            user_id TEXT NOT NULL REFERENCES "user" (id) ON DELETE CASCADE,
            role TEXT NOT NULL,
            PRIMARY KEY (user_id, role)
        ) WITHOUT ROWID;

        CREATE TABLE user_library (
            user_id TEXT NOT NULL REFERENCES "user" (id) ON DELETE CASCADE,
            library_id TEXT NOT NULL REFERENCES library (id) ON DELETE CASCADE,
            PRIMARY KEY (user_id, library_id)
        ) WITHOUT ROWID;
        CREATE INDEX ix_user_library_library ON user_library (library_id);

        -- labels_allow (allow = 1) and labels_exclude (allow = 0)
        CREATE TABLE user_sharing (
            user_id TEXT NOT NULL REFERENCES "user" (id) ON DELETE CASCADE,
            allow INTEGER NOT NULL,
            label TEXT NOT NULL,
            PRIMARY KEY (user_id, allow, label)
        ) WITHOUT ROWID;

        CREATE TABLE api_key (
            id TEXT PRIMARY KEY NOT NULL,
            user_id TEXT NOT NULL REFERENCES "user" (id) ON DELETE CASCADE,
            key_hash TEXT NOT NULL UNIQUE,
            comment TEXT NOT NULL,
            last_used_date TEXT NULL,
            created_date TEXT NOT NULL,
            last_modified_date TEXT NOT NULL
        );
        CREATE INDEX ix_api_key_user ON api_key (user_id);

        -- one-time codes that connect an app to an account (QR code); only HMACs of the codes are stored. A pairing is bound to
        -- the user's security stamp (a password change or "log out everywhere" ends it) and redeemed at most once.
        CREATE TABLE pairing (
            id TEXT PRIMARY KEY NOT NULL,
            user_id TEXT NOT NULL REFERENCES "user" (id) ON DELETE CASCADE,
            code_hash TEXT NOT NULL UNIQUE,
            short_hash TEXT NOT NULL,
            device_name TEXT NULL,
            base_url TEXT NOT NULL,
            security_stamp TEXT NOT NULL,
            expires_date TEXT NOT NULL,
            created_date TEXT NOT NULL,
            redeemed_date TEXT NULL,
            redeemed_device TEXT NULL,
            api_key_id TEXT NULL REFERENCES api_key (id) ON DELETE SET NULL
        );
        CREATE INDEX ix_pairing_user ON pairing (user_id);
        CREATE INDEX ix_pairing_short ON pairing (short_hash);

        -- an admin's decision about one file, keyed by library and path relative to the root so it survives rescans and the
        -- book row being recreated: INCLUDE (treat as a comic anyway) or IGNORE (keep it out of the catalogue)
        CREATE TABLE file_override (
            library_id TEXT NOT NULL REFERENCES library (id) ON DELETE CASCADE,
            path TEXT NOT NULL,
            action TEXT NOT NULL CHECK (action IN ('INCLUDE', 'IGNORE')),
            created_by TEXT NULL REFERENCES "user" (id) ON DELETE SET NULL,
            created_date TEXT NOT NULL,
            PRIMARY KEY (library_id, path)
        ) WITHOUT ROWID;

        -- resumable upload sessions; the bytes are in DataPath/uploads/{id}.part until the upload is completed
        CREATE TABLE upload (
            id TEXT PRIMARY KEY NOT NULL,
            user_id TEXT NOT NULL REFERENCES "user" (id) ON DELETE CASCADE,
            library_id TEXT NOT NULL REFERENCES library (id) ON DELETE CASCADE,
            series TEXT NULL,
            file_name TEXT NOT NULL,
            size INTEGER NOT NULL,
            xxh128 TEXT NULL,
            replaces_book_id TEXT NULL,
            received INTEGER NOT NULL DEFAULT 0,
            created_date TEXT NOT NULL,
            last_modified_date TEXT NOT NULL,
            placement TEXT NULL
        );
        CREATE INDEX ix_upload_user ON upload (user_id);
        CREATE INDEX ix_upload_modified ON upload (last_modified_date);

        CREATE TABLE read_progress (
            user_id TEXT NOT NULL REFERENCES "user" (id) ON DELETE CASCADE,
            book_id TEXT NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            page INTEGER NOT NULL,
            completed INTEGER NOT NULL,
            read_date TEXT NOT NULL,
            device_id TEXT NOT NULL DEFAULT '',
            device_name TEXT NOT NULL DEFAULT '',
            created_date TEXT NOT NULL,
            last_modified_date TEXT NOT NULL,
            PRIMARY KEY (user_id, book_id)
        ) WITHOUT ROWID;
        CREATE INDEX ix_read_progress_user_modified ON read_progress (user_id, last_modified_date);
        CREATE INDEX ix_read_progress_book ON read_progress (book_id);

        -- per user and series: counts of read / in progress (non-deleted) books, maintained on every progress change
        CREATE TABLE read_progress_series (
            user_id TEXT NOT NULL REFERENCES "user" (id) ON DELETE CASCADE,
            series_id TEXT NOT NULL REFERENCES series (id) ON DELETE CASCADE,
            read_count INTEGER NOT NULL,
            in_progress_count INTEGER NOT NULL,
            most_recent_read_date TEXT NULL,
            PRIMARY KEY (user_id, series_id)
        ) WITHOUT ROWID;
        CREATE INDEX ix_read_progress_series_series ON read_progress_series (series_id);
        CREATE INDEX ix_read_progress_series_ondeck ON read_progress_series (user_id, most_recent_read_date) WHERE in_progress_count = 0;

        CREATE TABLE collection (
            id TEXT PRIMARY KEY NOT NULL,
            name TEXT NOT NULL COLLATE NOCASE UNIQUE,
            ordered INTEGER NOT NULL DEFAULT 0,
            created_date TEXT NOT NULL,
            last_modified_date TEXT NOT NULL
        );

        CREATE TABLE collection_series (
            collection_id TEXT NOT NULL REFERENCES collection (id) ON DELETE CASCADE,
            series_id TEXT NOT NULL REFERENCES series (id) ON DELETE CASCADE,
            number INTEGER NOT NULL,
            PRIMARY KEY (collection_id, series_id)
        ) WITHOUT ROWID;
        CREATE INDEX ix_collection_series_series ON collection_series (series_id);

        CREATE TABLE readlist (
            id TEXT PRIMARY KEY NOT NULL,
            name TEXT NOT NULL COLLATE NOCASE UNIQUE,
            summary TEXT NOT NULL DEFAULT '',
            ordered INTEGER NOT NULL DEFAULT 1,
            created_date TEXT NOT NULL,
            last_modified_date TEXT NOT NULL
        );

        CREATE TABLE readlist_book (
            readlist_id TEXT NOT NULL REFERENCES readlist (id) ON DELETE CASCADE,
            book_id TEXT NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            number INTEGER NOT NULL,
            PRIMARY KEY (readlist_id, book_id)
        ) WITHOUT ROWID;
        CREATE INDEX ix_readlist_book_book ON readlist_book (book_id);

        -- thumbnails of books, series, read lists and collections; the image is a file under DataPath/thumbnails/
        CREATE TABLE thumbnail (
            id TEXT PRIMARY KEY NOT NULL,
            owner_kind TEXT NOT NULL CHECK (owner_kind IN ('book', 'series', 'readlist', 'collection')),
            owner_id TEXT NOT NULL,
            type TEXT NOT NULL CHECK (type IN ('GENERATED', 'SIDECAR', 'USER_UPLOADED')),
            selected INTEGER NOT NULL DEFAULT 0,
            file_name TEXT NOT NULL,
            media_type TEXT NOT NULL,
            file_size INTEGER NOT NULL,
            width INTEGER NOT NULL,
            height INTEGER NOT NULL,
            -- SIDECAR (local artwork): the image file in the library the stored cover was made from, with its size and time, so a
            -- rescan notices a changed or removed file without opening it
            source_path TEXT NULL,
            source_size INTEGER NULL,
            source_modified TEXT NULL,
            -- GENERATED cover of a book: the page (1-based) it was made from, so it is made again once another page is the cover page
            -- (docs/architecture.md, "Covers"); NULL for covers made before this was kept and for a text EPUB's cover image
            page INTEGER NULL,
            created_date TEXT NOT NULL,
            last_modified_date TEXT NOT NULL
        );
        CREATE INDEX ix_thumbnail_owner ON thumbnail (owner_kind, owner_id, selected);
        CREATE INDEX ix_thumbnail_sidecar ON thumbnail (type) WHERE type = 'SIDECAR';

        -- full-text search: one document per series and book; search_doc maps the FTS rowid to the entity
        CREATE TABLE search_doc (
            rowid INTEGER PRIMARY KEY,
            kind TEXT NOT NULL,
            entity_id TEXT NOT NULL,
            UNIQUE (kind, entity_id)
        );
        CREATE VIRTUAL TABLE search_fts USING fts5 (title, extra, tokenize = 'unicode61 remove_diacritics 2', prefix = '2 3');

        """ + ConversionHistorySql + PendingTaskSql + """

        """ + DuplicateChoiceSql + BookOcrSql + BookIsbnSql + RemoteSyncSql + ShelfSql + BookPdfMetadataSql + ImportSql + """

        -- monotonic log of changes for the StripWolf sync endpoint (user_id null: visible to everyone with access);
        -- hard deletions of series and books record their library_id, so /sync lists a deleted id only to users who could see it
        CREATE TABLE change_log (
            seq INTEGER PRIMARY KEY AUTOINCREMENT,
            kind TEXT NOT NULL,
            entity_id TEXT NOT NULL,
            user_id TEXT NULL,
            deleted INTEGER NOT NULL DEFAULT 0,
            created_date TEXT NOT NULL,
            library_id TEXT NULL
        );
        -- finds the rows a later change of the same entity supersedes (SyncRepository.PruneAsync)
        CREATE INDEX ix_change_log_entity ON change_log (entity_id, seq);

        -- hard deletes: clean thumbnails, search documents and log the deletion
        CREATE TRIGGER tr_book_deleted AFTER DELETE ON book BEGIN
            DELETE FROM thumbnail WHERE owner_kind = 'book' AND owner_id = OLD.id;
            DELETE FROM search_fts WHERE rowid = (SELECT rowid FROM search_doc WHERE kind = 'book' AND entity_id = OLD.id);
            DELETE FROM search_doc WHERE kind = 'book' AND entity_id = OLD.id;
            INSERT INTO change_log (kind, entity_id, user_id, deleted, created_date, library_id) VALUES ('book', OLD.id, NULL, 1, strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), OLD.library_id);
        END;
        CREATE TRIGGER tr_series_deleted AFTER DELETE ON series BEGIN
            DELETE FROM thumbnail WHERE owner_kind = 'series' AND owner_id = OLD.id;
            DELETE FROM search_fts WHERE rowid = (SELECT rowid FROM search_doc WHERE kind = 'series' AND entity_id = OLD.id);
            DELETE FROM search_doc WHERE kind = 'series' AND entity_id = OLD.id;
            INSERT INTO change_log (kind, entity_id, user_id, deleted, created_date, library_id) VALUES ('series', OLD.id, NULL, 1, strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), OLD.library_id);
        END;
        CREATE TRIGGER tr_readlist_deleted AFTER DELETE ON readlist BEGIN
            DELETE FROM thumbnail WHERE owner_kind = 'readlist' AND owner_id = OLD.id;
            INSERT INTO change_log (kind, entity_id, user_id, deleted, created_date) VALUES ('readlist', OLD.id, NULL, 1, strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));
        END;
        CREATE TRIGGER tr_collection_deleted AFTER DELETE ON collection BEGIN
            DELETE FROM thumbnail WHERE owner_kind = 'collection' AND owner_id = OLD.id;
            INSERT INTO change_log (kind, entity_id, user_id, deleted, created_date) VALUES ('collection', OLD.id, NULL, 1, strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));
        END;

        INSERT INTO meta (key, value) VALUES ('change_log_min_cursor', '0');
        """);

    /// <summary>
    /// The pages of the books: the largest table (millions of rows), so a row holds nothing the server can get elsewhere. Also used by
    /// <see cref="SlimMediaPages"/>.
    /// </summary>
    private const string MediaPageSql = """
        CREATE UNIQUE INDEX ix_book_key ON book (book_key);

        CREATE TABLE media_page (
            book_key INTEGER NOT NULL REFERENCES book (book_key) ON DELETE CASCADE,
            number INTEGER NOT NULL,
            -- the page's archive entry, only when crc32 and file_size do not say which one it is (docs/architecture.md, "Page rows"):
            -- the format declares no CRC-32, or two pages of the book share both; NULL otherwise and for PDFs
            file_name TEXT NULL,
            -- a code of PageSql.MediaTypes, or the media type itself when it has none
            media_type NOT NULL,
            width INTEGER NULL,
            height INTEGER NULL,
            file_size INTEGER NULL,
            -- XXH3-128 of the page's bytes as Komga's page hashes, only for pages whose crc32 and size repeat in other books of
            -- libraries with hash_pages (docs/architecture.md, "Repeated pages"); '' when not hashed
            file_hash TEXT NOT NULL DEFAULT '',
            -- the CRC-32 the archive's entry list declares for the page (ZIP, RAR, 7-Zip, EPUB); NULL when it declares none
            crc32 INTEGER NULL,
            -- from ComicInfo <Pages>: normalized page types separated by spaces (FrontCover, Story, Deleted, ...), double page, bookmark
            page_type TEXT NULL,
            double_page INTEGER NOT NULL DEFAULT 0,
            bookmark TEXT NULL,
            PRIMARY KEY (book_key, number)
        ) WITHOUT ROWID;
        CREATE INDEX ix_media_page_typed ON media_page (book_key) WHERE page_type IS NOT NULL;
        CREATE INDEX ix_media_page_hash ON media_page (file_hash) WHERE file_hash <> '';
        """;

    /// <summary>
    /// Rewrites the page table of a pre-release database, which repeated the book's id, the entry name and the media type as text in
    /// every row and indexed every checksum (about two thirds of the whole file), into the form of <see cref="MediaPageSql"/>. One transaction: a server stopped in between
    /// starts over. The daily maintenance gives the freed space back.
    /// </summary>
    private static void SlimMediaPages(DbSession session)
    {
        if (!HasColumn(session, "media_page", "book_id"))
        {
            return;
        }
        session.InTransaction(s =>
        {
            if (!HasColumn(s, "book", "book_key"))
            {
                s.Exec("ALTER TABLE book ADD COLUMN book_key INTEGER NULL;");
            }
            // keys in the order of the ids, the order of the old table: both tables are read and written from start to end
            s.Exec($"""
                UPDATE book SET book_key = k.n FROM (SELECT id, ROW_NUMBER() OVER (ORDER BY id) AS n FROM book) k WHERE k.id = book.id;
                DROP INDEX IF EXISTS ix_media_page_typed;
                DROP INDEX IF EXISTS ix_media_page_crc;
                DROP INDEX IF EXISTS ix_media_page_hash;
                ALTER TABLE media_page RENAME TO media_page_old;
                {MediaPageSql}
                INSERT INTO media_page (book_key, number, file_name, media_type, width, height, file_size, file_hash, crc32, page_type, double_page, bookmark)
                SELECT b.book_key, p.number,
                    CASE WHEN p.file_name = '' OR (p.crc32 IS NOT NULL AND p.file_size IS NOT NULL AND p.same = 1) THEN NULL ELSE p.file_name END,
                    {PageSql.MediaTypeCode("p.media_type")}, p.width, p.height, p.file_size, p.file_hash, p.crc32, p.page_type, p.double_page, p.bookmark
                FROM (SELECT *, COUNT(*) OVER (PARTITION BY book_id, crc32, file_size) AS same FROM media_page_old) p
                CROSS JOIN book b ON b.id = p.book_id;
                DROP TABLE media_page_old;
                """);
            return true;
        });
    }

    /// <summary>
    /// Column changes made to the initial migration after pre-releases had applied it (nothing is released yet), run on every open
    /// like <see cref="ConversionHistorySql"/>, so they must stay idempotent. The conversion target library became the library's write
    /// folder: <c>library.write_path</c> and <c>book.converted_file</c> are added; CBZs an older pre-release stored as books of a
    /// target library (<c>converted_from_book_id</c>) become ordinary books there and no longer hide their originals.
    /// </summary>
    internal static void PatchPreRelease(DbSession session)
    {
        if (!HasColumn(session, "series", "folder"))
        {
            // first: re-indexing books, which other steps do, reads folder_author. The next scan fills both.
            session.Exec("ALTER TABLE series ADD COLUMN folder TEXT NOT NULL DEFAULT ''; ALTER TABLE series ADD COLUMN folder_author TEXT NULL;");
            session.Exec("CREATE INDEX ix_series_folder_author ON series (folder_author) WHERE folder_author IS NOT NULL;");
            session.Exec("ALTER TABLE library ADD COLUMN folder_rules TEXT NOT NULL DEFAULT '';");
        }
        if (!HasColumn(session, "library", "folder_target"))
        {
            session.Exec("ALTER TABLE library ADD COLUMN folder_target TEXT NOT NULL DEFAULT 'NONE';");
        }
        WidenDuplicateChoiceReasons(session);
        // moves between libraries look books up by size and time in every library
        session.Exec("DROP INDEX IF EXISTS ix_book_library_size; CREATE INDEX IF NOT EXISTS ix_book_size_time ON book (file_size, file_last_modified);");
        AddBookGtin(session);
        MergeKnownHashes(session);
        AddOriginalReplacedDate(session);
        if (!HasColumn(session, "import_item", "converted"))
        {
            // imports converted to CBZ before they are placed, and the hash of the placed file (docs/imports.md)
            session.Exec("ALTER TABLE import_item ADD COLUMN converted INTEGER NOT NULL DEFAULT 0;");
            session.Exec("ALTER TABLE import_item ADD COLUMN placed_hash TEXT NULL;");
        }
        if (!HasColumn(session, "remote_import", "known_hashes"))
        {
            // the other checksums the remote server knows the book by (JSON array)
            session.Exec("ALTER TABLE remote_import ADD COLUMN known_hashes TEXT NOT NULL DEFAULT '[]';");
        }
        if (!HasColumn(session, "import_item", "quality"))
        {
            // an import compared with the library's copy, and the book a better copy replaces (docs/imports.md, "Better copies")
            session.Exec("ALTER TABLE import_item ADD COLUMN quality TEXT NULL;");
            session.Exec("ALTER TABLE import_item ADD COLUMN replaces_book_id TEXT NULL;");
        }
        if (!HasColumn(session, "import_folder", "clean_up"))
        {
            // the files an import folder cleans up (docs/imports.md, "Files that are no comics"); null: the default list
            session.Exec("ALTER TABLE import_folder ADD COLUMN clean_up TEXT NULL;");
        }
        if (!HasColumn(session, "series_catalogue_match", "list_only"))
        {
            // volumes the server found by itself, for their issue lists only (docs/missing-books.md)
            session.Exec("ALTER TABLE series_catalogue_match ADD COLUMN list_only INTEGER NOT NULL DEFAULT 0;");
        }
        if (!HasColumn(session, "missing_remote_book", "remote_library"))
        {
            // found before the library's name was kept: their series are looked up again soon (no numbers looked for = due)
            session.Exec("""
                ALTER TABLE missing_remote_book ADD COLUMN remote_library TEXT NOT NULL DEFAULT '';
                UPDATE missing_remote_check SET numbers = '' WHERE EXISTS (SELECT 1 FROM missing_remote_book b
                    WHERE b.series_id = missing_remote_check.series_id AND b.remote_id = missing_remote_check.remote_id);
                """);
        }
        if (!HasColumn(session, "upload", "placement"))
        {
            // where an upload goes: AUTO, SERIES or ONESHOT (UploadPlacements); null for the sessions started before
            session.Exec("ALTER TABLE upload ADD COLUMN placement TEXT NULL;");
        }
        if (!HasColumn(session, "book_ocr", "code"))
        {
            // the barcode number (a UPC with its add-on) the OCR read on a cover or indicia page, and that page (docs/ocr.md)
            session.Exec("ALTER TABLE book_ocr ADD COLUMN code TEXT NULL; ALTER TABLE book_ocr ADD COLUMN code_page INTEGER NULL;");
        }
        if (!HasColumn(session, "book_ocr", "read_pages"))
        {
            // which pages the OCR read and which it could not read, shown on the book page (docs/ocr.md, "A book's search")
            session.Exec("ALTER TABLE book_ocr ADD COLUMN read_pages TEXT NULL; ALTER TABLE book_ocr ADD COLUMN failed_pages TEXT NULL;");
        }
        if (!HasColumn(session, "book_barcode", "unread_page"))
        {
            // the page with a barcode that could not be read, for the OCR's close-up (docs/ocr.md)
            session.Exec("ALTER TABLE book_barcode ADD COLUMN unread_page INTEGER NULL;");
        }
        if (!HasColumn(session, "library", "write_path"))
        {
            session.Exec("ALTER TABLE library ADD COLUMN write_path TEXT NULL;");
        }
        if (!HasColumn(session, "book", "converted_file"))
        {
            session.Exec("ALTER TABLE book ADD COLUMN converted_file TEXT NULL;");
        }
        if (!HasColumn(session, "book", "converted_file_size"))
        {
            // filled by StoredCbzs on start for the CBZs stored before
            session.Exec("ALTER TABLE book ADD COLUMN converted_file_size INTEGER NULL;");
        }
        if (!HasColumn(session, "book", "converted_smaller"))
        {
            session.Exec("ALTER TABLE book ADD COLUMN converted_smaller INTEGER NOT NULL DEFAULT 0;");
        }
        if (!HasColumn(session, "book", "converted_replaces"))
        {
            session.Exec("ALTER TABLE book ADD COLUMN converted_replaces INTEGER NOT NULL DEFAULT 0;");
        }
        // a CBZ's book is looked up by its path each time one is recorded
        session.Exec("CREATE INDEX IF NOT EXISTS ix_book_converted_file ON book (converted_file) WHERE converted_file IS NOT NULL;");
        if (!HasColumn(session, "media_page", "crc32"))
        {
            session.Exec("ALTER TABLE media_page ADD COLUMN crc32 INTEGER NULL;");
        }
        SlimMediaPages(session);
        if (!HasColumn(session, "media", "page_crcs"))
        {
            session.Exec("ALTER TABLE media ADD COLUMN page_crcs INTEGER NOT NULL DEFAULT 0;");
        }
        if (!HasColumn(session, "book_metadata", "reading_direction"))
        {
            // a book's own reading direction; a metadata refresh fills it for the books scanned before (docs/comicinfo.md, "Manga")
            session.Exec("ALTER TABLE book_metadata ADD COLUMN reading_direction TEXT NULL; ALTER TABLE book_metadata ADD COLUMN reading_direction_lock INTEGER NOT NULL DEFAULT 0;");
        }
        if (!HasColumn(session, "thumbnail", "page"))
        {
            // the page a generated cover was made from (docs/architecture.md, "Covers")
            session.Exec("ALTER TABLE thumbnail ADD COLUMN page INTEGER NULL;");
        }
        if (!HasColumn(session, "media", "panels_read"))
        {
            // the panel task reads the ACBF panels of the books analyzed before (docs/panels.md)
            session.Exec("ALTER TABLE media ADD COLUMN panels_read INTEGER NOT NULL DEFAULT 0;");
        }
        if (!HasColumn(session, "media", "comment_detail"))
        {
            session.Exec("ALTER TABLE media ADD COLUMN comment_detail TEXT NULL;");
        }
        if (!HasColumn(session, "media", "content_samples"))
        {
            // filled by the next analysis of a PDF ("Check again" on the ignored files list)
            session.Exec("ALTER TABLE media ADD COLUMN content_samples TEXT NULL;");
        }
        if (!HasColumn(session, "library", "import_ocr_isbn"))
        {
            session.Exec("ALTER TABLE library ADD COLUMN import_ocr_isbn INTEGER NOT NULL DEFAULT 0;");
        }
        if (!HasColumn(session, "library", "scan_disk_reads"))
        {
            session.Exec("ALTER TABLE library ADD COLUMN scan_disk_reads INTEGER NOT NULL DEFAULT 0;");
        }
        if (!HasColumn(session, "library", "scan_workers"))
        {
            session.Exec("ALTER TABLE library ADD COLUMN scan_workers INTEGER NOT NULL DEFAULT 0; ALTER TABLE library ADD COLUMN scan_read_kilobytes INTEGER NOT NULL DEFAULT 0;");
        }
        if (!HasColumn(session, "library", "background_priority"))
        {
            session.Exec("ALTER TABLE library ADD COLUMN background_priority INTEGER NOT NULL DEFAULT 0;");
        }
        if (!HasColumn(session, "library", "write_details_to_files"))
        {
            session.Exec("ALTER TABLE library ADD COLUMN write_details_to_files INTEGER NOT NULL DEFAULT 0;");
        }
        if (!HasColumn(session, "library", "match_isbn_by_title"))
        {
            session.Exec("ALTER TABLE library ADD COLUMN match_isbn_by_title INTEGER NOT NULL DEFAULT 0;");
        }
        if (!HasColumn(session, "library", "convert_archives"))
        {
            session.Exec("ALTER TABLE library ADD COLUMN convert_archives INTEGER NOT NULL DEFAULT 0;");
        }
        PatchSyncRemote(session);
        if (!HasColumn(session, "sync_remote", "sync"))
        {
            // remote servers are also used to pick books to import (docs/imports.md): the remotes added before all sync
            session.Exec("ALTER TABLE sync_remote ADD COLUMN sync INTEGER NOT NULL DEFAULT 1;");
        }
        if (!HasColumn(session, "sync_run", "books_waiting"))
        {
            session.Exec("""
                ALTER TABLE sync_run ADD COLUMN books_waiting INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE sync_run ADD COLUMN series_waiting INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE sync_run ADD COLUMN new_libraries TEXT NOT NULL DEFAULT '[]';
                """);
        }
        if (HasColumn(session, "book", "converted_from_book_id"))
        {
            session.Exec("""
                UPDATE book SET supersedes_book_id = NULL WHERE converted_from_book_id IS NOT NULL AND supersedes_book_id = converted_from_book_id;
                UPDATE book SET converted_from_book_id = NULL, converted_source_stamp = NULL WHERE converted_from_book_id IS NOT NULL;
                """);
        }
        AddBookPublisher(session);
    }

    /// <summary>
    /// Gives the books of a pre-release database their own publisher, from the catalogue answers kept for their ISBN or UPC (a book
    /// with a ComicInfo.xml gets its file's with the next metadata refresh), and takes the catalogues' notes out of the names of
    /// authors (<see cref="CreatorNames"/>), once: with the column. Edited authors, and those a PDF filled, stay as they are.
    /// </summary>
    private static void AddBookPublisher(DbSession session)
    {
        if (HasColumn(session, "book_metadata", "publisher"))
        {
            return;
        }
        session.InTransaction(s =>
        {
            s.Exec("""
                ALTER TABLE book_metadata ADD COLUMN publisher TEXT NOT NULL DEFAULT '';
                ALTER TABLE book_metadata ADD COLUMN publisher_lock INTEGER NOT NULL DEFAULT 0;
                -- the national libraries first, as the default source lists ask them
                UPDATE book_metadata SET publisher = COALESCE((
                    SELECT json_extract(l.record, '$.publisher') FROM book_isbn_lookup bl JOIN isbn_lookup l ON l.isbn = bl.isbn
                    WHERE bl.book_id = book_metadata.book_id AND l.result = 'FOUND' AND json_extract(l.record, '$.publisher') IS NOT NULL
                    ORDER BY CASE l.source WHEN 'OPENLIBRARY' THEN 1 WHEN 'GOOGLEBOOKS' THEN 2 ELSE 0 END, l.source LIMIT 1), '')
                WHERE NOT EXISTS (SELECT 1 FROM book_comicinfo c WHERE c.book_id = book_metadata.book_id);
                """);
            var books = new Dictionary<string, List<Author>>(StringComparer.Ordinal);
            using (var select = s.NewCommand("""
                SELECT a.book_id, a.name, a.role FROM book_author a JOIN book_metadata bm ON bm.book_id = a.book_id
                WHERE bm.authors_lock = 0 AND NOT EXISTS (SELECT 1 FROM book_pdf_metadata p WHERE p.book_id = a.book_id AND p.authors IS NOT NULL)
                ORDER BY a.book_id, a.position
                """))
            using (var reader = select.ExecuteReader())
            {
                while (reader.Read())
                {
                    if (!books.TryGetValue(reader.GetString(0), out var authors))
                    {
                        books[reader.GetString(0)] = authors = [];
                    }
                    authors.Add(new Author(reader.GetString(1), reader.GetString(2)));
                }
            }
            var series = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (bookId, authors) in books)
            {
                var clean = authors.Select(a => a with { Name = CreatorNames.Clean(a.Name) }).ToList();
                if (clean.SequenceEqual(authors))
                {
                    continue;
                }
                MetadataWrites.ReplaceBookAuthors(s, bookId, clean);
                Writes.IndexBook(s, bookId);
                if (Writes.SeriesOfBook(s, bookId) is { } seriesId)
                {
                    series.Add(seriesId);
                }
            }
            foreach (var seriesId in series)
            {
                MetadataWrites.RefreshSeriesAggregates(s, seriesId);
            }
            return true;
        });
    }

    /// <summary>
    /// The first pre-release of the remote sync had one target library per remote (<c>library_id NOT NULL</c>, deleting the library
    /// deleted the remote) and a list of excluded remote libraries. The table is rebuilt with the library mapping's columns: the old
    /// target becomes the library for unmapped remote libraries, and every excluded one a "not synced" mapping row. Foreign keys are
    /// off while the table is swapped, so the rows that point to the remotes (exclusions, copied books) stay.
    /// </summary>
    private static void PatchSyncRemote(DbSession session)
    {
        if (!HasColumn(session, "sync_remote", "excluded_library_ids"))
        {
            return;
        }
        session.Exec("PRAGMA foreign_keys=OFF;");
        try
        {
            session.InTransaction(s =>
            {
                s.Exec("""
                    CREATE TABLE sync_remote_new (
                        id TEXT PRIMARY KEY NOT NULL,
                        name TEXT NOT NULL,
                        kind TEXT NOT NULL,
                        url TEXT NOT NULL,
                        api_key_sealed BLOB NOT NULL,
                        key_hint TEXT NOT NULL,
                        library_id TEXT NULL REFERENCES library (id) ON DELETE SET NULL,
                        schedule_hours INTEGER NOT NULL DEFAULT 0,
                        keep_in_target INTEGER NOT NULL DEFAULT 0,
                        review_all INTEGER NOT NULL DEFAULT 0,
                        skip_labels TEXT NOT NULL DEFAULT '[]',
                        tag_label TEXT NULL,
                        created_date TEXT NOT NULL,
                        last_modified_date TEXT NOT NULL
                    );
                    INSERT INTO sync_remote_new (id, name, kind, url, api_key_sealed, key_hint, library_id, schedule_hours, created_date, last_modified_date)
                        SELECT id, name, kind, url, api_key_sealed, key_hint, library_id, schedule_hours, created_date, last_modified_date FROM sync_remote;
                    INSERT OR IGNORE INTO sync_remote_library (remote_id, remote_library_id, name, local_library_id, decided, first_seen_date)
                        SELECT r.id, j.value, j.value, NULL, 1, r.created_date FROM sync_remote r, json_each(r.excluded_library_ids) j;
                    DROP TABLE sync_remote;
                    ALTER TABLE sync_remote_new RENAME TO sync_remote;
                    """);
                return true;
            });
        }
        finally
        {
            session.Exec("PRAGMA foreign_keys=ON;");
        }
    }

    /// <summary>
    /// The books whose original a CBZ replaced (the search condition <c>originalReplaced</c>). Those replaced before it was noted are a
    /// CBZ the server wrote, with a conversion from another format in the history; smaller copies of a CBZ cannot be told apart.
    /// </summary>
    private static void AddOriginalReplacedDate(DbSession session)
    {
        if (HasColumn(session, "book_file_write", "original_replaced_date"))
        {
            return;
        }
        session.InTransaction(s =>
        {
            s.Exec("""
                ALTER TABLE book_file_write ADD COLUMN original_replaced_date TEXT NULL;
                UPDATE book_file_write SET original_replaced_date = written_date
                WHERE written_date IS NOT NULL
                  AND book_id IN (SELECT h.book_id FROM conversion_history h WHERE h.error IS NULL AND h.source <> 'SMALLER')
                  AND EXISTS (SELECT 1 FROM book b WHERE b.id = book_file_write.book_id AND b.converted_file IS NULL AND b.url LIKE '%.cbz');
                """);
            return true;
        });
    }

    /// <summary>The hashes of uploads and of the server's last write moved into <c>book_known_hash</c>, which keeps every one</summary>
    private static void MergeKnownHashes(DbSession session)
    {
        if (!HasColumn(session, "book_received_hash", "file_hash"))
        {
            return;
        }
        session.InTransaction(s =>
        {
            s.Exec("""
                INSERT OR IGNORE INTO book_known_hash (book_id, file_hash) SELECT book_id, file_hash FROM book_received_hash WHERE file_hash <> '';
                INSERT OR IGNORE INTO book_known_hash (book_id, file_hash) SELECT book_id, written_hash FROM book_file_write WHERE written_hash <> '';
                DROP TABLE book_received_hash;
                DROP INDEX IF EXISTS ix_book_file_write_hash;
                """);
            return true;
        });
    }

    private static bool HasColumn(DbSession session, string table, string column)
    {
        using var command = session.NewCommand("SELECT COUNT(*) FROM pragma_table_info($t) WHERE name = $c");
        command.P("$t", table).P("$c", column);
        return command.ScalarLong() > 0;
    }

    /// <summary>
    /// Page hashes an admin decided on (Komga's known page hashes; added in place before the first release, run on every open like
    /// <see cref="ConversionHistorySql"/>, so it must stay idempotent)
    /// </summary>
    internal const string PageHashSql = """
        -- a page image (by its XXH3-128, media_page.file_hash) an admin decided on, as Komga's page_hash: action DELETE_AUTO or
        -- DELETE_MANUAL skips the page in the readers of every book with hash_pages (files are never changed), IGNORE keeps it and
        -- takes it off the list of repeated pages; size: the page's byte size (NULL when unknown); delete_count stays 0 (nothing is
        -- ever deleted from a file)
        CREATE TABLE IF NOT EXISTS page_hash (
            hash TEXT PRIMARY KEY NOT NULL,
            size INTEGER NULL,
            action TEXT NOT NULL,
            delete_count INTEGER NOT NULL DEFAULT 0,
            created_date TEXT NOT NULL,
            last_modified_date TEXT NOT NULL
        ) WITHOUT ROWID;
        """;

    /// <summary>
    /// The copy an admin keeps per group of duplicates (added in place before the first release; <see cref="MigrationRunner"/> also
    /// runs it on databases made before it existed, so it must stay idempotent)
    /// </summary>
    internal const string DuplicateChoiceSql = """
        -- per group of GET duplicates (reason FILE: key = file hash, ISBN: key = ISBN-13, GTIN: key = Gtin.DuplicateKey) the book an admin keeps; the other books of
        -- the group are the copies to clean up. Only a hint: nothing is hidden or deleted because of it. A choice whose book is no
        -- longer in its group (deleted, moved, hash or ISBN changed) counts as undecided.
        CREATE TABLE IF NOT EXISTS duplicate_choice (
            reason TEXT NOT NULL CHECK (reason IN ('FILE', 'ISBN', 'GTIN')),
            key TEXT NOT NULL,
            kept_book_id TEXT NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            chosen_by TEXT NULL REFERENCES "user" (id) ON DELETE SET NULL,
            chosen_date TEXT NOT NULL,
            PRIMARY KEY (reason, key)
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_duplicate_choice_kept ON duplicate_choice (kept_book_id);
        """;

    internal const string BookGtinSql = """
        -- the barcode numbers of a book that are not ISBNs, as duplicate keys (Gtin.DuplicateKey: normalized, periodical and internal
        -- codes left out), per source: COMICINFO (the ComicInfo.xml GTIN, written with book_comicinfo) and BARCODE (book_barcode.code,
        -- written with the barcode scan); the GTIN groups of GET duplicates are made from it
        CREATE TABLE IF NOT EXISTS book_gtin (
            book_id TEXT NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            source TEXT NOT NULL,
            gtin TEXT NOT NULL,
            PRIMARY KEY (book_id, source)
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_book_gtin_gtin ON book_gtin (gtin, book_id);
        """;

    /// <summary>
    /// Creates <c>book_gtin</c> (added in place before the first release) and, on a database made before it existed, fills it from the
    /// stored ComicInfo GTINs and barcode codes; runs on every open, so it must stay idempotent
    /// </summary>
    internal static void AddBookGtin(DbSession session)
    {
        using (var exists = session.NewCommand("SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'book_gtin'"))
        {
            if (exists.ScalarLong() > 0)
            {
                return;
            }
        }
        session.InTransaction(s =>
        {
            s.Exec(BookGtinSql);
            var rows = new List<(string BookId, string Source, string Code)>();
            using (var read = s.NewCommand($"""
                SELECT book_id, '{IsbnSources.ComicInfo}', gtin FROM book_comicinfo WHERE gtin IS NOT NULL AND gtin <> ''
                UNION ALL
                SELECT book_id, '{IsbnSources.Barcode}', code FROM book_barcode WHERE code IS NOT NULL AND code <> ''
                """))
            {
                using var reader = read.ExecuteReader();
                while (reader.Read())
                {
                    rows.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
                }
            }
            foreach (var (bookId, source, code) in rows)
            {
                Writes.SetGtin(s, bookId, source, code);
            }
            return true;
        });
    }

    /// <summary>
    /// Pre-release databases made <c>duplicate_choice</c> when its reasons were only FILE and ISBN: the table is made again with the
    /// GTIN reason allowed, keeping the choices (idempotent: nothing happens once the check allows GTIN)
    /// </summary>
    private static void WidenDuplicateChoiceReasons(DbSession session)
    {
        using (var sql = session.NewCommand("SELECT sql FROM sqlite_master WHERE type = 'table' AND name = 'duplicate_choice'"))
        {
            if (sql.ScalarString() is not { } create || create.Contains("'GTIN'", StringComparison.Ordinal))
            {
                return;
            }
        }
        session.InTransaction(s =>
        {
            s.Exec("""
                ALTER TABLE duplicate_choice RENAME TO duplicate_choice_old;
                DROP INDEX IF EXISTS ix_duplicate_choice_kept;
                """);
            s.Exec(DuplicateChoiceSql);
            s.Exec("""
                INSERT INTO duplicate_choice (reason, key, kept_book_id, chosen_by, chosen_date)
                SELECT reason, key, kept_book_id, chosen_by, chosen_date FROM duplicate_choice_old;
                DROP TABLE duplicate_choice_old;
                """);
            return true;
        });
    }

    /// <summary>
    /// The PDF metadata a book was filled with (added in place before the first release; <see cref="MigrationRunner"/> also runs it
    /// on databases made before it existed, so it must stay idempotent)
    /// </summary>
    internal const string BookPdfMetadataSql = """
        -- the values a PDF's document information (/Title, /Subject, /Author, /Keywords) filled into empty book fields, docs/architecture.md,
        -- "PDF metadata": a field still holding its value counts as empty for a catalogue lookup and for the next analysis of the file,
        -- a changed value (an edit, ComicInfo.xml, a catalogue) is never touched. null: the field was not filled from the PDF.
        -- authors and tags: the names, one per line
        CREATE TABLE IF NOT EXISTS book_pdf_metadata (
            book_id TEXT PRIMARY KEY NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            title TEXT NULL,
            summary TEXT NULL,
            authors TEXT NULL,
            tags TEXT NULL
        ) WITHOUT ROWID;

        """;

    /// <summary>
    /// The OCR search of imprint pages (added in place before the first release; <see cref="MigrationRunner"/> also runs it on
    /// databases made before it existed, so it must stay idempotent)
    /// </summary>
    internal const string BookOcrSql = """
        -- the OCR search for an ISBN on a book's imprint page (library option importOcrIsbn, docs/ocr.md): the file state it read
        -- (size, modification time) and the reader version; read again only when the file changed, or when nothing was found and the
        -- reader is newer. result: FOUND (isbn holds it, page and line where it was read), NONE (text pages were read, no ISBN),
        -- NO_TEXT_PAGE (none of the pages looked at holds only text), FAILED (a page could not be read). pages: the text pages read.
        -- code: the barcode number read as text on a cover or indicia page (a UPC: 13 digits, a space and the 5-digit add-on, as
        -- book_barcode.code), whatever the ISBN result; code_page: its page. read_pages: the pages the OCR read, in the order read
        -- (text pages and the covers read whole, comma-separated), failed_pages: the pages that could not be read
        CREATE TABLE IF NOT EXISTS book_ocr (
            book_id TEXT PRIMARY KEY NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            file_size INTEGER NOT NULL,
            file_last_modified TEXT NOT NULL,
            reader_version INTEGER NOT NULL,
            result TEXT NOT NULL,
            isbn TEXT NULL,
            page INTEGER NULL,
            line TEXT NULL,
            pages INTEGER NOT NULL DEFAULT 0,
            seconds REAL NOT NULL DEFAULT 0,
            scanned_date TEXT NOT NULL,
            code TEXT NULL,
            code_page INTEGER NULL,
            read_pages TEXT NULL,
            failed_pages TEXT NULL
        ) WITHOUT ROWID;

        -- what the OCR searches of a book learned per page, kept so a later search (a new search version) need not read the file
        -- again (docs/ocr.md, "What is kept"); valid for the file state of the book's book_ocr row. lines: the lines read on the
        -- page (UTF-8, one per line, zlib-compressed; version: the ImprintPages.ReadVersion it was read with), NULL for a page the
        -- text page test turned down (version: its TextPage.Version)
        CREATE TABLE IF NOT EXISTS book_ocr_page (
            book_id TEXT NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            page INTEGER NOT NULL,
            version INTEGER NOT NULL,
            lines BLOB NULL,
            PRIMARY KEY (book_id, page)
        );
        """;

    /// <summary>
    /// Every ISBN found for a book, the primary one (book_metadata.isbn) among them (added in place before the first release, run on
    /// every open like <see cref="BookOcrSql"/>, so it must stay idempotent)
    /// </summary>
    internal const string BookIsbnSql = """
        -- the ISBNs a source found for a book (docs/isbn-lookup.md, "Several ISBNs"), per source in its order of preference
        -- (position 0 first): OCR (every ISBN on the page the OCR took its ISBN from, the print and the PDF edition's). The primary
        -- ISBN stays book_metadata.isbn; the others are the book's other ISBNs: shown on the book, tried by the catalogue lookup,
        -- and matched by the duplicates
        CREATE TABLE IF NOT EXISTS book_isbn (
            book_id TEXT NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            source TEXT NOT NULL,
            isbn TEXT NOT NULL,
            position INTEGER NOT NULL,
            PRIMARY KEY (book_id, source, isbn)
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_book_isbn_isbn ON book_isbn (isbn, book_id);
        """;

    /// <summary>
    /// Syncing books from other servers and sharing books with them (docs/remote-sync.md; added in place before the first release,
    /// run on every open like <see cref="ConversionHistorySql"/>, so it must stay idempotent)
    /// </summary>
    internal const string RemoteSyncSql = """
        -- remote servers (Komga or StripWolf) whose books are copied into local libraries; api_key_sealed: the remote's API key,
        -- AES-GCM encrypted with a key derived from the server secret (it must be sent, so it cannot be hashed); key_hint: its last
        -- four characters; library_id: where remote libraries without a mapping go (NULL: not synced until mapped); keep_in_target:
        -- books never join a series of another local library; review_all: every new series waits for a decision; skip_labels:
        -- remote series with one of these labels are not synced (JSON array); tag_label: put on series a sync creates
        CREATE TABLE IF NOT EXISTS sync_remote (
            id TEXT PRIMARY KEY NOT NULL,
            name TEXT NOT NULL,
            kind TEXT NOT NULL,
            url TEXT NOT NULL,
            api_key_sealed BLOB NOT NULL,
            key_hint TEXT NOT NULL,
            library_id TEXT NULL REFERENCES library (id) ON DELETE SET NULL,
            schedule_hours INTEGER NOT NULL DEFAULT 0,
            keep_in_target INTEGER NOT NULL DEFAULT 0,
            review_all INTEGER NOT NULL DEFAULT 0,
            skip_labels TEXT NOT NULL DEFAULT '[]',
            tag_label TEXT NULL,
            created_date TEXT NOT NULL,
            last_modified_date TEXT NOT NULL,
            sync INTEGER NOT NULL DEFAULT 1
        );
        -- where each remote library goes: local_library_id NULL = not synced; decided 0 = new on the remote (follows
        -- sync_remote.library_id until an admin maps it)
        CREATE TABLE IF NOT EXISTS sync_remote_library (
            remote_id TEXT NOT NULL REFERENCES sync_remote (id) ON DELETE CASCADE,
            remote_library_id TEXT NOT NULL,
            name TEXT NOT NULL,
            local_library_id TEXT NULL REFERENCES library (id) ON DELETE SET NULL,
            decided INTEGER NOT NULL DEFAULT 0,
            first_seen_date TEXT NOT NULL,
            PRIMARY KEY (remote_id, remote_library_id)
        ) WITHOUT ROWID;
        -- where the books of a remote series go: a local series, or a new series in a local library (automatic: remembered from
        -- the first copy, not an admin's choice); a row whose targets are both gone counts as undecided
        CREATE TABLE IF NOT EXISTS sync_placement (
            remote_id TEXT NOT NULL REFERENCES sync_remote (id) ON DELETE CASCADE,
            series_id TEXT NOT NULL,
            title TEXT NOT NULL,
            local_series_id TEXT NULL REFERENCES series (id) ON DELETE SET NULL,
            local_library_id TEXT NULL REFERENCES library (id) ON DELETE SET NULL,
            automatic INTEGER NOT NULL DEFAULT 0,
            created_date TEXT NOT NULL,
            PRIMARY KEY (remote_id, series_id)
        ) WITHOUT ROWID;
        -- remote series whose missing books wait for an admin's decision (replaced by every run of the remote); candidates: JSON
        -- array of local series ids of the same name
        CREATE TABLE IF NOT EXISTS sync_review (
            remote_id TEXT NOT NULL REFERENCES sync_remote (id) ON DELETE CASCADE,
            series_id TEXT NOT NULL,
            library_id TEXT NOT NULL,
            title TEXT NOT NULL,
            folder TEXT NULL,
            books INTEGER NOT NULL,
            bytes INTEGER NOT NULL,
            reason TEXT NOT NULL,
            target_library_id TEXT NOT NULL,
            suggested_series_id TEXT NULL,
            candidates TEXT NOT NULL DEFAULT '[]',
            updated_date TEXT NOT NULL,
            PRIMARY KEY (remote_id, series_id)
        ) WITHOUT ROWID;
        -- remote series that are never synced
        CREATE TABLE IF NOT EXISTS sync_exclusion (
            remote_id TEXT NOT NULL REFERENCES sync_remote (id) ON DELETE CASCADE,
            series_id TEXT NOT NULL,
            title TEXT NOT NULL,
            library_id TEXT NOT NULL,
            created_date TEXT NOT NULL,
            PRIMARY KEY (remote_id, series_id)
        ) WITHOUT ROWID;
        -- remote books a run copied: never copied again, even when the local copy is deleted later
        CREATE TABLE IF NOT EXISTS sync_copied (
            remote_id TEXT NOT NULL REFERENCES sync_remote (id) ON DELETE CASCADE,
            remote_book_id TEXT NOT NULL,
            file_hash TEXT NOT NULL,
            local_book_id TEXT NULL,
            copied_date TEXT NOT NULL,
            PRIMARY KEY (remote_id, remote_book_id)
        ) WITHOUT ROWID;
        -- the report of every run (RemoteSyncRepository keeps the newest 500); no foreign key: the report outlives its remote
        CREATE TABLE IF NOT EXISTS sync_run (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            remote_id TEXT NOT NULL,
            remote_name TEXT NOT NULL,
            trigger TEXT NOT NULL,
            state TEXT NOT NULL,
            dry_run INTEGER NOT NULL DEFAULT 0,
            queued_date TEXT NOT NULL,
            started_date TEXT NULL,
            ended_date TEXT NULL,
            books_seen INTEGER NOT NULL DEFAULT 0,
            books_present INTEGER NOT NULL DEFAULT 0,
            books_excluded INTEGER NOT NULL DEFAULT 0,
            books_missing INTEGER NOT NULL DEFAULT 0,
            books_waiting INTEGER NOT NULL DEFAULT 0,
            series_waiting INTEGER NOT NULL DEFAULT 0,
            new_libraries TEXT NOT NULL DEFAULT '[]',
            books_copied INTEGER NOT NULL DEFAULT 0,
            books_failed INTEGER NOT NULL DEFAULT 0,
            bytes_copied INTEGER NOT NULL DEFAULT 0,
            bytes_missing INTEGER NOT NULL DEFAULT 0,
            error TEXT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_sync_run_remote ON sync_run (remote_id, id);
        -- the books of a run: copied, failed, or missing (a dry run); at most RemoteSyncRepository.MaxRunBooks per run
        CREATE TABLE IF NOT EXISTS sync_run_book (
            run_id INTEGER NOT NULL REFERENCES sync_run (id) ON DELETE CASCADE,
            position INTEGER NOT NULL,
            remote_book_id TEXT NOT NULL,
            series TEXT NOT NULL,
            name TEXT NOT NULL,
            size INTEGER NOT NULL,
            result TEXT NOT NULL,
            error TEXT NULL,
            local_book_id TEXT NULL,
            PRIMARY KEY (run_id, position)
        ) WITHOUT ROWID;
        -- the local libraries other servers may copy from (sync source API, users with SERVER_SYNC); none by default
        CREATE TABLE IF NOT EXISTS sync_share (
            library_id TEXT PRIMARY KEY NOT NULL REFERENCES library (id) ON DELETE CASCADE
        ) WITHOUT ROWID;
        """;

    /// <summary>
    /// Import folders (docs/imports.md; added in place before the first release, run on every open like
    /// <see cref="ConversionHistorySql"/>, so it must stay idempotent)
    /// </summary>
    internal const string ImportSql = """
        -- the import folder (inbox) of a library; mode WHEN_SURE or ASK; clean_up: the endings of the files that are no comics and are
        -- moved out of the way ('.nfo .nzb'), '' for none, NULL for the default list (a folder set before the list existed)
        CREATE TABLE IF NOT EXISTS import_folder (
            library_id TEXT PRIMARY KEY NOT NULL REFERENCES library (id) ON DELETE CASCADE,
            path TEXT NOT NULL,
            mode TEXT NOT NULL DEFAULT 'WHEN_SURE',
            created_date TEXT NOT NULL,
            last_modified_date TEXT NOT NULL,
            clean_up TEXT NULL
        );
        -- a file found in an import folder: path relative to it; clues, target and quality as JSON (ImportClue[], ImportTarget,
        -- ImportQualityComparison); replaces_book_id: the library's book a better copy replaces (supersedes);
        -- placed_path: the book file it became; original_path: the original kept in .imported (or .rejected), null once deleted
        CREATE TABLE IF NOT EXISTS import_item (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            library_id TEXT NOT NULL REFERENCES import_folder (library_id) ON DELETE CASCADE,
            path TEXT NOT NULL,
            file_size INTEGER NOT NULL,
            file_last_modified TEXT NOT NULL,
            file_hash TEXT NOT NULL DEFAULT '',
            format TEXT NULL,
            pages INTEGER NOT NULL DEFAULT 0,
            state TEXT NOT NULL,
            reason TEXT NULL,
            detail TEXT NULL,
            clues TEXT NOT NULL DEFAULT '[]',
            target TEXT NULL,
            duplicate_book_id TEXT NULL,
            held INTEGER NOT NULL DEFAULT 0,
            book_id TEXT NULL,
            placed_path TEXT NULL,
            original_path TEXT NULL,
            original_size INTEGER NOT NULL DEFAULT 0,
            placed_date TEXT NULL,
            created_date TEXT NOT NULL,
            last_modified_date TEXT NOT NULL,
            converted INTEGER NOT NULL DEFAULT 0,
            placed_hash TEXT NULL,
            quality TEXT NULL,
            replaces_book_id TEXT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_import_item_library ON import_item (library_id, state, last_modified_date);
        -- the journal: every file operation of an import item, so a placement can be undone
        CREATE TABLE IF NOT EXISTS import_operation (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            item_id INTEGER NOT NULL REFERENCES import_item (id) ON DELETE CASCADE,
            kind TEXT NOT NULL,
            source TEXT NOT NULL,
            destination TEXT NULL,
            hash TEXT NULL,
            date TEXT NOT NULL,
            undone_date TEXT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_import_operation_item ON import_operation (item_id, id);
        -- a book an admin picked on a remote server to import: downloaded one at a time into the import folder of library_id, then
        -- imported like any file put there; path: where it is written, relative to that folder (set once its download starts)
        CREATE TABLE IF NOT EXISTS remote_import (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            remote_id TEXT NOT NULL REFERENCES sync_remote (id) ON DELETE CASCADE,
            remote_book_id TEXT NOT NULL,
            library_id TEXT NOT NULL REFERENCES import_folder (library_id) ON DELETE CASCADE,
            series TEXT NOT NULL,
            folder TEXT NULL,
            file_name TEXT NOT NULL,
            size INTEGER NOT NULL,
            hash TEXT NOT NULL DEFAULT '',
            isbn TEXT NOT NULL DEFAULT '',
            oneshot INTEGER NOT NULL DEFAULT 0,
            known_hashes TEXT NOT NULL DEFAULT '[]',
            state TEXT NOT NULL,
            error TEXT NULL,
            path TEXT NULL,
            created_date TEXT NOT NULL,
            ended_date TEXT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_remote_import_remote ON remote_import (remote_id, remote_book_id);
        CREATE INDEX IF NOT EXISTS ix_remote_import_state ON remote_import (state, id);
        """;

    internal const string ShelfSql = """
        -- shelves (StripWolf): a named rule over series labels (series_sharing_label), genres and tags (shelf_term). shelf_label kind ANY: a series needs one of
        -- them; NONE: a series with one is left out. shelf_library: only these libraries (none: all). user_shelf: a user with rows
        -- sees only the series of those shelves (their user_sharing rows are derived from them by ShelfRepository).
        CREATE TABLE IF NOT EXISTS shelf (
            id TEXT PRIMARY KEY NOT NULL,
            name TEXT NOT NULL UNIQUE COLLATE NOCASE,
            created_date TEXT NOT NULL,
            last_modified_date TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS shelf_label (
            shelf_id TEXT NOT NULL REFERENCES shelf (id) ON DELETE CASCADE,
            kind TEXT NOT NULL CHECK (kind IN ('ANY', 'NONE')),
            label TEXT NOT NULL COLLATE NOCASE,
            PRIMARY KEY (shelf_id, kind, label)
        ) WITHOUT ROWID;
        -- genres and tags of a shelf's rule (labels are in shelf_label): field GENRE matches series_genre, TAG series_tag and
        -- series_books_tag; kind as in shelf_label (a NONE match always keeps a series off)
        CREATE TABLE IF NOT EXISTS shelf_term (
            shelf_id TEXT NOT NULL REFERENCES shelf (id) ON DELETE CASCADE,
            field TEXT NOT NULL CHECK (field IN ('GENRE', 'TAG')),
            kind TEXT NOT NULL CHECK (kind IN ('ANY', 'NONE')),
            value TEXT NOT NULL COLLATE NOCASE,
            PRIMARY KEY (shelf_id, field, kind, value)
        ) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS shelf_library (
            shelf_id TEXT NOT NULL REFERENCES shelf (id) ON DELETE CASCADE,
            library_id TEXT NOT NULL REFERENCES library (id) ON DELETE CASCADE,
            PRIMARY KEY (shelf_id, library_id)
        ) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS user_shelf (
            user_id TEXT NOT NULL REFERENCES "user" (id) ON DELETE CASCADE,
            shelf_id TEXT NOT NULL REFERENCES shelf (id) ON DELETE CASCADE,
            PRIMARY KEY (user_id, shelf_id)
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_user_shelf_shelf ON user_shelf (shelf_id);
        -- labelled series that left the disk for good (GoneSeriesSql in Persistence): no foreign keys, the record outlives the series and
        -- its library; a book hashed later with one of the hashes gives the labels back to its series and removes the record
        CREATE TABLE IF NOT EXISTS gone_series (
            id TEXT PRIMARY KEY NOT NULL,
            title TEXT NOT NULL,
            library_name TEXT NOT NULL,
            gone_date TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS gone_series_label (
            gone_id TEXT NOT NULL REFERENCES gone_series (id) ON DELETE CASCADE,
            label TEXT NOT NULL COLLATE NOCASE,
            PRIMARY KEY (gone_id, label)
        ) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS gone_series_book (
            file_hash TEXT NOT NULL,
            gone_id TEXT NOT NULL REFERENCES gone_series (id) ON DELETE CASCADE,
            PRIMARY KEY (file_hash, gone_id)
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_gone_series_book_gone ON gone_series_book (gone_id);

        """;

    /// <summary>
    /// The finished scans and scan test runs per library with their settings (added in place before the first release;
    /// <see cref="MigrationRunner"/> also runs it on databases made before it existed, so it must stay idempotent)
    /// </summary>
    internal const string ScanHistorySql = """
        -- finished scans, analyses and scan test runs (docs/scan-speed.md), the newest 100 per library (ScanHistoryRepository)
        CREATE TABLE IF NOT EXISTS scan_history (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            library_id TEXT NOT NULL REFERENCES library (id) ON DELETE CASCADE,
            kind TEXT NOT NULL,
            outcome TEXT NOT NULL,
            started_date TEXT NOT NULL,
            seconds REAL NOT NULL,
            files_found INTEGER NOT NULL,
            books_analyzed INTEGER NOT NULL,
            bytes_read INTEGER NOT NULL,
            errors INTEGER NOT NULL,
            analysis_seconds REAL NOT NULL,
            cpu_seconds REAL NOT NULL,
            workers INTEGER NOT NULL,
            -- 0: no limit
            disk_reads INTEGER NOT NULL,
            read_kilobytes INTEGER NOT NULL,
            hash_files INTEGER NOT NULL,
            -- readers or an admin's pause slowed it down
            slowed INTEGER NOT NULL,
            test_id TEXT NULL,
            test_step TEXT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_scan_history_library ON scan_history (library_id, id);
        """;

    /// <summary>
    /// The access log (added in place before the first release, run on every open like <see cref="ConversionHistorySql"/>, so it must
    /// stay idempotent)
    /// </summary>
    internal const string AccessAttemptSql = """
        -- requests without a signed-in user, one row per client address and UTC day (AccessAttemptRepository, docs/access-log.md):
        -- counters, first and last request, the latest User-Agent and failed account name, and up to 12 paths as lines
        -- "count<TAB>status<TAB>method<TAB>path"; old rows are deleted after StripWolf:AccessLog:RetentionDays, at most 20,000 kept
        CREATE TABLE IF NOT EXISTS access_attempt (
            day TEXT NOT NULL,
            address TEXT NOT NULL,
            first_seen TEXT NOT NULL,
            last_seen TEXT NOT NULL,
            requests INTEGER NOT NULL,
            visits INTEGER NOT NULL,
            failed_sign_ins INTEGER NOT NULL,
            denied INTEGER NOT NULL,
            not_found INTEGER NOT NULL,
            signed_in INTEGER NOT NULL DEFAULT 0,
            user_agent TEXT NULL,
            account TEXT NULL,
            paths TEXT NOT NULL,
            unlisted_requests INTEGER NOT NULL,
            PRIMARY KEY (day, address)
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_access_attempt_last_seen ON access_attempt (last_seen);
        """;

    /// <summary>
    /// The conversion history (added in place before the first release; <see cref="MigrationRunner"/> also runs it on databases made
    /// before it existed, so it must stay idempotent)
    /// </summary>
    internal const string ConversionHistorySql = """
        -- the latest finished conversions to CBZ (ConversionHistoryRepository keeps the newest 2,000): what was converted, why, where
        -- the CBZ went, how long it took, or why it failed; ids and names are copies (no foreign keys: the history outlives the book)
        CREATE TABLE IF NOT EXISTS conversion_history (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            ended_date TEXT NOT NULL,
            book_id TEXT NOT NULL,
            book_name TEXT NOT NULL,
            library_id TEXT NOT NULL,
            source TEXT NOT NULL,
            reason TEXT NOT NULL,
            destination TEXT NOT NULL,
            target_library_id TEXT NULL,
            target_book_id TEXT NULL,
            target_file TEXT NULL,
            pages INTEGER NOT NULL,
            bytes INTEGER NOT NULL,
            seconds REAL NOT NULL,
            error TEXT NULL
        );
        """;

    /// <summary>
    /// The panels of book pages (docs/panels.md; added in place before the first release, run on every open like
    /// <see cref="ConversionHistorySql"/>, so it must stay idempotent)
    /// </summary>
    internal const string PagePanelSql = """
        -- the panels of one page in reading order (PanelCodec: normalized 0..1 boxes, polygons where the frame is no rectangle);
        -- source ACBF (the comic's own ACBF frames, reviewed), DETECTED or EDITED (PanelSources). file_name, crc32 and file_size are
        -- the page's when the row was written, so a new analysis can find the page again after the pages moved
        CREATE TABLE IF NOT EXISTS page_panel (
            book_id TEXT NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            number INTEGER NOT NULL,
            source TEXT NOT NULL,
            reviewed INTEGER NOT NULL DEFAULT 0,
            panels TEXT NOT NULL,
            panel_count INTEGER NOT NULL DEFAULT 0,
            file_name TEXT NOT NULL DEFAULT '',
            crc32 INTEGER NULL,
            file_size INTEGER NULL,
            last_modified_date TEXT NOT NULL,
            PRIMARY KEY (book_id, number)
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_page_panel_source ON page_panel (source, book_id);

        -- page types a person set in the panel editor (docs/panels.md); they win over ComicInfo's and are applied to media_page.
        -- file_name, crc32 and file_size find the page again after a new analysis, like page_panel
        CREATE TABLE IF NOT EXISTS page_edit (
            book_id TEXT NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            number INTEGER NOT NULL,
            page_type TEXT NULL,
            double_page INTEGER NOT NULL DEFAULT 0,
            file_name TEXT NOT NULL DEFAULT '',
            crc32 INTEGER NULL,
            file_size INTEGER NULL,
            last_modified_date TEXT NOT NULL,
            PRIMARY KEY (book_id, number)
        ) WITHOUT ROWID;
        """;

    /// <summary>
    /// The background tasks that were queued or running when the server stopped (added in place before the first release, run on
    /// every open like <see cref="ConversionHistorySql"/>, so it must stay idempotent)
    /// </summary>
    internal const string PendingTaskSql = """
        -- tasks an admin, a schedule or the file watcher asked for that had not finished when the server stopped
        -- (PendingTaskRepository): written at shutdown, queued again and deleted at the next start; no foreign keys, a task whose
        -- library, series or book is gone does nothing
        CREATE TABLE IF NOT EXISTS pending_task (
            position INTEGER PRIMARY KEY,
            kind TEXT NOT NULL,
            library_id TEXT NOT NULL,
            series_id TEXT NULL,
            book_id TEXT NULL,
            deep INTEGER NOT NULL DEFAULT 0
        );
        """;

    /// <summary>
    /// The other checksums of the books (added in place before the first release, run on every open like
    /// <see cref="ConversionHistorySql"/>, so it must stay idempotent)
    /// </summary>
    internal const string BookKnownHashSql = """
        -- the other checksums (XXH3-128) a book is known by, besides book.file_hash: the file of an upload as it arrived, every version
        -- the server wrote over the book's file (details, panels, a converted or smaller copy in the original's place), every download
        -- that was not the file itself, and what another server knew the book by. docs/data-layer.md, "Checksums of a book"
        CREATE TABLE IF NOT EXISTS book_known_hash (
            book_id TEXT NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            file_hash TEXT NOT NULL,
            PRIMARY KEY (book_id, file_hash)
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_book_known_hash_hash ON book_known_hash (file_hash);
        """;

    /// <summary>
    /// Book files the server wrote into (details or panels, docs/comicinfo.md "Writing details into the files"); added in place before
    /// the first release and run on every open like <see cref="ConversionHistorySql"/>, so it must stay idempotent
    /// </summary>
    internal const string BookFileWriteSql = """
        -- the server's own writes into a book file: content_hash is the file's hash before the first of them, which book.file_hash
        -- keeps (a write changes details, not pages: clients must not see a replaced file, duplicates still match);
        -- written_hash is the hash of the file as it is now, so a hash read later tells the server's write or an earlier version
        -- (book_known_hash; book.file_hash stays) from a file replaced by someone else (the row goes). details_checked_date: when the
        -- automatic write-back last compared the book's details with its file (library option write_details_to_files). original_replaced_date: when
        -- the server's CBZ took the original's place (docs/architecture.md, "Replacing the originals")
        CREATE TABLE IF NOT EXISTS book_file_write (
            book_id TEXT PRIMARY KEY NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            content_hash TEXT NOT NULL DEFAULT '',
            written_hash TEXT NOT NULL DEFAULT '',
            written_date TEXT NULL,
            details_checked_date TEXT NULL,
            original_replaced_date TEXT NULL
        ) WITHOUT ROWID;
        """;

    /// <summary>
    /// Book files on their way from a write folder into the root; added in place before the first release and run on every open like
    /// <see cref="ConversionHistorySql"/>, so it must stay idempotent
    /// </summary>
    internal const string WriteFolderMoveSql = """
        -- a file that is being copied from the library's write folder to its root (docs/architecture.md, "Moving books into the root"):
        -- noted before the first byte and deleted once the book has its new path, so the next scan finishes what a killed server left
        CREATE TABLE IF NOT EXISTS write_folder_move (
            library_id TEXT NOT NULL REFERENCES library (id) ON DELETE CASCADE,
            source TEXT NOT NULL,
            target TEXT NOT NULL,
            PRIMARY KEY (library_id, source)
        ) WITHOUT ROWID;
        """;

    /// <summary>
    /// The runs that arranged a library's files, and what they moved; added in place before the first release and run on every open like
    /// <see cref="ConversionHistorySql"/>, so it must stay idempotent
    /// </summary>
    internal const string FolderArrangementSql = """
        -- a run an admin approved (docs/folder-structure.md, "Arranging the files"); all paths are relative to the library folder, '/' separated
        CREATE TABLE IF NOT EXISTS folder_arrangement (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            library_id TEXT NOT NULL REFERENCES library (id) ON DELETE CASCADE,
            target TEXT NOT NULL,
            created_date TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_folder_arrangement_library ON folder_arrangement (library_id, id);
        -- a series of the run. state: WAITING, MOVING (noted before the first file moves, so the next scan finishes what a killed server
        -- left), MOVED, LEFT (problem and detail say why), UNDOING, UNDONE. joined: its books went into another series.
        -- mark_from: its folder was marked as one series; mark_to: the new folder got that mark
        CREATE TABLE IF NOT EXISTS folder_arrangement_series (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            arrangement_id INTEGER NOT NULL REFERENCES folder_arrangement (id) ON DELETE CASCADE,
            series_id TEXT NOT NULL,
            title TEXT NOT NULL,
            folder_from TEXT NOT NULL,
            folder_to TEXT NOT NULL,
            state TEXT NOT NULL,
            joined INTEGER NOT NULL DEFAULT 0,
            mark_from INTEGER NOT NULL DEFAULT 0,
            mark_to INTEGER NOT NULL DEFAULT 0,
            problem TEXT NULL,
            detail TEXT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_folder_arrangement_series_run ON folder_arrangement_series (arrangement_id, state);
        -- a file of it; book_id: null for a file beside the books (cover.jpg); loose: it lay outside the folder of its series (loose_book_join)
        CREATE TABLE IF NOT EXISTS folder_arrangement_file (
            series_move_id INTEGER NOT NULL REFERENCES folder_arrangement_series (id) ON DELETE CASCADE,
            source TEXT NOT NULL,
            target TEXT NOT NULL,
            book_id TEXT NULL,
            loose INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY (series_move_id, source)
        ) WITHOUT ROWID;
        """;

    internal const string LooseBookJoinSql = """
        -- a book file an admin put in another series than the one of its folder (docs/loose-books.md; first only for loose books, files
        -- in a library's root or one-shots folder): the scanner shows it in that series, the file stays where it is. Paths, because
        -- the scanner works with them (it follows renames); a join whose file or series folder is gone does nothing
        CREATE TABLE IF NOT EXISTS loose_book_join (
            library_id TEXT NOT NULL REFERENCES library (id) ON DELETE CASCADE,
            book_url TEXT NOT NULL,
            series_url TEXT NOT NULL,
            joined_by TEXT NULL REFERENCES "user" (id) ON DELETE SET NULL,
            joined_date TEXT NOT NULL,
            PRIMARY KEY (library_id, book_url)
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_loose_book_join_series ON loose_book_join (library_id, series_url);
        """;

    /// <summary>
    /// Setup links (added in place before the first release; <see cref="MigrationRunner"/> runs it on every open, so it must stay
    /// idempotent)
    /// </summary>
    internal const string AccountSetupSql = """
        -- a one-time link with which a user chooses their own password (docs/api-auth.md, "Setup links"): an admin makes it for a new
        -- user without a password, or for a user who forgot theirs. Only an HMAC of the code is stored. At most one per user; bound to
        -- the user's security stamp, so a password change or "sign out everywhere" ends it, and it is deleted once used.
        CREATE TABLE IF NOT EXISTS account_setup (
            user_id TEXT PRIMARY KEY NOT NULL REFERENCES "user" (id) ON DELETE CASCADE,
            code_hash TEXT NOT NULL UNIQUE,
            security_stamp TEXT NOT NULL,
            expires_date TEXT NOT NULL,
            created_by TEXT NULL REFERENCES "user" (id) ON DELETE SET NULL,
            created_date TEXT NOT NULL
        ) WITHOUT ROWID;

        """;

    /// <summary>
    /// Covers a person chose (docs/architecture.md, "Covers"); added in place before the first release and run on every open like
    /// <see cref="ConversionHistorySql"/>, so it must stay idempotent
    /// </summary>
    internal const string CoverChoiceSql = """
        -- the part of a book's cover page its generated cover is made from, chosen by a person: fractions of the page (EXIF
        -- orientation applied); all four NULL = the whole page. No row: the automatic choice (a wrap-around scan's front cover)
        CREATE TABLE IF NOT EXISTS book_cover (
            book_id TEXT PRIMARY KEY NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            crop_left REAL NULL,
            crop_top REAL NULL,
            crop_width REAL NULL,
            crop_height REAL NULL,
            chosen_date TEXT NOT NULL
        ) WITHOUT ROWID;
        -- the book whose cover a series shows, chosen by a person: wins over the library's seriesCover rule and over local artwork
        -- (cover.jpg); an uploaded series poster that is selected wins over it (selecting one removes the row)
        CREATE TABLE IF NOT EXISTS series_cover_book (
            series_id TEXT PRIMARY KEY NOT NULL REFERENCES series (id) ON DELETE CASCADE,
            book_id TEXT NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            chosen_date TEXT NOT NULL
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_series_cover_book_book ON series_cover_book (book_id);
        -- the automatic front cover of a wrap-around scan moved to the fold between spine and front cover found in the cover page's
        -- pixels (CoverCrop.AlignToFold) when its cover was made: page = the cover page it was found on (1-based); fractions as in
        -- book_cover. Used only while that page is still the cover page and nobody chose a crop
        CREATE TABLE IF NOT EXISTS book_cover_fold (
            book_id TEXT PRIMARY KEY NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            page INTEGER NOT NULL,
            crop_left REAL NOT NULL,
            crop_top REAL NOT NULL,
            crop_width REAL NOT NULL,
            crop_height REAL NOT NULL
        ) WITHOUT ROWID;
        -- the generated cover (thumbnail id) that the crop of wide covers last looked at and the cover page it had then: settled, also
        -- when it stays whole (a landscape album). A cover made again has another id, so it is looked at again
        CREATE TABLE IF NOT EXISTS book_cover_checked (
            book_id TEXT PRIMARY KEY NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            thumbnail_id TEXT NOT NULL,
            page INTEGER NOT NULL
        ) WITHOUT ROWID;
        """;

    /// <summary>
    /// Identification results taken from an identification file (docs/identification-file.md; added in place before the first release,
    /// run on every open like <see cref="ConversionHistorySql"/>, so it must stay idempotent)
    /// </summary>
    internal const string KnownIdentificationSql = """
        -- what the barcode search and the OCR found in a book file elsewhere (another server, or this one before it was set up again),
        -- by the file's XXH3-128 (book.file_hash), from an identification file an admin uploaded: a book with that hash takes the
        -- results over before its library's searches would read it (docs/identification-file.md). has_barcode/has_ocr: which
        -- results the record holds; record: the file's line of the book file (JSON, zlib-compressed)
        CREATE TABLE IF NOT EXISTS known_identification (
            file_hash TEXT PRIMARY KEY NOT NULL,
            has_barcode INTEGER NOT NULL,
            has_ocr INTEGER NOT NULL,
            record BLOB NOT NULL,
            imported_date TEXT NOT NULL
        );
        """;

    /// <summary>
    /// The computers that help with the barcode and text searches (docs/helpers.md; added in place before the first release, run on
    /// every open like <see cref="ConversionHistorySql"/>, so it must stay idempotent)
    /// </summary>
    internal const string HelperSql = """
        -- key_hash: HMAC-SHA256 of the helper's key; books and codes: what it did so far
        CREATE TABLE IF NOT EXISTS helper (
            id TEXT PRIMARY KEY NOT NULL,
            name TEXT NOT NULL,
            key_hash TEXT NOT NULL UNIQUE,
            created_date TEXT NOT NULL,
            last_seen_date TEXT NULL,
            books INTEGER NOT NULL DEFAULT 0,
            codes INTEGER NOT NULL DEFAULT 0
        );
        """;

    /// <summary>
    /// The background title search of books without an ISBN (library option match_isbn_by_title, docs/isbn-lookup.md, "Matching by
    /// title"; added in place before the first release, run on every open like <see cref="ConversionHistorySql"/>, so it must stay
    /// idempotent)
    /// </summary>
    internal const string BookTitleMatchSql = """
        -- the last title search of a book: result MATCHED (isbn became the book's ISBN, source MATCHED; never searched again, so an ISBN
        -- a person removed stays removed), NONE (no sure match), SKIPPED (nothing to search: no title of its own, no catalogue for its
        -- language; both searched again after StripWolf:IsbnLookup:TitleMatchRetryDays) or FAILED (a catalogue could not be asked:
        -- again after FailedRetryHours); isbn and score: the best candidate, also when it was not sure enough
        CREATE TABLE IF NOT EXISTS book_title_match (
            book_id TEXT PRIMARY KEY NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            result TEXT NOT NULL,
            isbn TEXT NULL,
            score REAL NULL,
            searched_date TEXT NOT NULL
        ) WITHOUT ROWID;
        """;

    /// <summary>
    /// Series matched to a catalogue volume and books to its issues (docs/isbn-lookup.md, "Find in catalogue"); added in place before
    /// the first release and run on every open like <see cref="ConversionHistorySql"/>, so it must stay idempotent
    /// </summary>
    internal const string CatalogueMatchSql = """
        -- the catalogue volume (a series of Metron or the Grand Comics Database) an admin matched a series to: the series' books are
        -- lined up with its issues by number, also books that come later. list_only: the server found the volume by itself, only its
        -- issue list is used (what is missing); no book is matched
        CREATE TABLE IF NOT EXISTS series_catalogue_match (
            series_id TEXT PRIMARY KEY NOT NULL REFERENCES series (id) ON DELETE CASCADE,
            source TEXT NOT NULL,
            volume_id TEXT NOT NULL,
            volume_name TEXT NOT NULL,
            year_began INTEGER NULL,
            matched_by TEXT NULL REFERENCES "user" (id) ON DELETE SET NULL,
            matched_date TEXT NOT NULL,
            list_only INTEGER NOT NULL DEFAULT 0
        ) WITHOUT ROWID;
        -- the background search for a series' volume by its title (docs/missing-books.md): FOUND, NONE (no sure one: searched again later
        -- or under a new title), FAILED (tried again), DISMISSED (an admin forgot the volume: not searched again)
        CREATE TABLE IF NOT EXISTS series_volume_search (
            series_id TEXT PRIMARY KEY NOT NULL REFERENCES series (id) ON DELETE CASCADE,
            title TEXT NOT NULL,
            result TEXT NOT NULL,
            searched_date TEXT NOT NULL
        ) WITHOUT ROWID;
        -- a book of such a series and its issue. state: PENDING (the issue's details are still to be fetched and filled in), APPLIED
        -- (fields: what was filled), FAILED (the catalogue could not be asked: tried again), NONE (the volume had no issue with the book's
        -- number when it was checked: checked again later or when the number changes), SKIPPED (an admin left it unticked: never
        -- matched by itself). number: the book's number when it was matched; by_person: an admin ticked it (else matched by number
        -- when the book came); record: the issue's details as fetched (JSON), so a failed fill does not ask again
        CREATE TABLE IF NOT EXISTS book_catalogue_match (
            book_id TEXT PRIMARY KEY NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            series_id TEXT NOT NULL,
            source TEXT NOT NULL,
            volume_id TEXT NOT NULL,
            issue_id TEXT NOT NULL DEFAULT '',
            number TEXT NOT NULL DEFAULT '',
            state TEXT NOT NULL,
            fields TEXT NOT NULL DEFAULT '',
            by_person INTEGER NOT NULL DEFAULT 0,
            record TEXT NULL,
            matched_date TEXT NOT NULL,
            checked_date TEXT NOT NULL
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_book_catalogue_match_series ON book_catalogue_match (series_id);
        CREATE INDEX IF NOT EXISTS ix_book_catalogue_match_state ON book_catalogue_match (state) WHERE state IN ('PENDING', 'FAILED');
        -- the issues of the volume a series is matched to, as the catalogue listed them on checked_date, so the series page can show
        -- which are missing without asking the catalogue; a list of another volume than the series' own counts as none
        CREATE TABLE IF NOT EXISTS series_catalogue_list (
            series_id TEXT PRIMARY KEY NOT NULL REFERENCES series (id) ON DELETE CASCADE,
            source TEXT NOT NULL,
            volume_id TEXT NOT NULL,
            checked_date TEXT NOT NULL
        ) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS series_catalogue_issue (
            series_id TEXT NOT NULL REFERENCES series_catalogue_list (series_id) ON DELETE CASCADE,
            position INTEGER NOT NULL,
            issue_id TEXT NOT NULL,
            number TEXT NOT NULL,
            cover_date TEXT NULL,
            PRIMARY KEY (series_id, position)
        ) WITHOUT ROWID;
        """;

    /// <summary>
    /// Missing books (docs/missing-books.md); added in place before the first release and run on every open like
    /// <see cref="ConversionHistorySql"/>, so it must stay idempotent
    /// </summary>
    internal const string MissingBooksSql = """
        -- an admin's decisions about a series' missing numbers: complete = nothing is missing; ignored: numbers that are not missing
        -- ("4,17"). The missing numbers themselves are worked out from the books when they are asked for
        CREATE TABLE IF NOT EXISTS missing_choice (
            series_id TEXT PRIMARY KEY NOT NULL REFERENCES series (id) ON DELETE CASCADE,
            complete INTEGER NOT NULL DEFAULT 0,
            ignored TEXT NOT NULL DEFAULT ''
        ) WITHOUT ROWID;
        -- a series looked up on a remote server; numbers: those missing then ("4,17"), a new one makes the look-up due again
        CREATE TABLE IF NOT EXISTS missing_remote_check (
            series_id TEXT NOT NULL REFERENCES series (id) ON DELETE CASCADE,
            remote_id TEXT NOT NULL REFERENCES sync_remote (id) ON DELETE CASCADE,
            checked_date TEXT NOT NULL,
            numbers TEXT NOT NULL,
            error TEXT NULL,
            PRIMARY KEY (series_id, remote_id)
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_missing_remote_check_remote ON missing_remote_check (remote_id);
        -- the books such a look-up found (missing here, or newer than the last one here)
        CREATE TABLE IF NOT EXISTS missing_remote_book (
            series_id TEXT NOT NULL REFERENCES series (id) ON DELETE CASCADE,
            remote_id TEXT NOT NULL REFERENCES sync_remote (id) ON DELETE CASCADE,
            remote_book_id TEXT NOT NULL,
            remote_series_id TEXT NOT NULL,
            number INTEGER NOT NULL,
            title TEXT NOT NULL,
            file_name TEXT NOT NULL,
            size INTEGER NOT NULL,
            remote_library TEXT NOT NULL DEFAULT '', -- the name of its library there
            PRIMARY KEY (series_id, remote_id, remote_book_id)
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_missing_remote_book_remote ON missing_remote_book (remote_id);
        """;

    /// <summary>
    /// The recent lists a user has seen (docs/stripwolf-api.md, "Recent lists"); added in place before the first release and run on
    /// every open like <see cref="ConversionHistorySql"/>, so it must stay idempotent
    /// </summary>
    internal const string RecentSeenSql = """
        -- up to when a user marked the recently added and updated lists as seen: theirs only show what is newer. No row: everything
        CREATE TABLE IF NOT EXISTS recent_seen (
            user_id TEXT PRIMARY KEY NOT NULL REFERENCES "user" (id) ON DELETE CASCADE,
            seen_date TEXT NOT NULL
        ) WITHOUT ROWID;
        """;

    /// <summary>
    /// The users' own bookmarks on pages (docs/stripwolf-api.md, "Page bookmarks"); added in place before the first release and run on
    /// every open like <see cref="ConversionHistorySql"/>, so it must stay idempotent
    /// </summary>
    internal const string PageBookmarkSql = """
        -- a user's own bookmark on a page (the bookmarks inside the file are media_page.bookmark). A removed one stays as a row with
        -- deleted = 1, so that an older change a device made offline does not bring it back
        CREATE TABLE IF NOT EXISTS page_bookmark (
            user_id TEXT NOT NULL REFERENCES "user" (id) ON DELETE CASCADE,
            book_id TEXT NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            page INTEGER NOT NULL,
            note TEXT NOT NULL DEFAULT '',
            deleted INTEGER NOT NULL DEFAULT 0,
            created_date TEXT NOT NULL,
            last_modified_date TEXT NOT NULL,
            PRIMARY KEY (user_id, book_id, page)
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_page_bookmark_book ON page_bookmark (book_id);
        """;

    /// <summary>
    /// What the users still want to read and which series they set aside (docs/stripwolf-api.md, "Want to read and set aside"); added in
    /// place before the first release and run on every open like <see cref="ConversionHistorySql"/>, so it must stay idempotent
    /// </summary>
    internal const string ReadingMarkSql = """
        -- mark: WANT_TO_READ or SET_ASIDE. set_date NULL: taken away again, kept so that an older change a device made offline does
        -- not bring it back. Whether a mark still counts depends on what was read since (Sql/ReadingMarkSql.cs)
        CREATE TABLE IF NOT EXISTS reading_mark_series (
            user_id TEXT NOT NULL REFERENCES "user" (id) ON DELETE CASCADE,
            series_id TEXT NOT NULL REFERENCES series (id) ON DELETE CASCADE,
            mark TEXT NOT NULL,
            set_date TEXT NULL,
            changed_date TEXT NOT NULL,
            PRIMARY KEY (user_id, series_id, mark)
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_reading_mark_series_series ON reading_mark_series (series_id);
        CREATE TABLE IF NOT EXISTS reading_mark_book (
            user_id TEXT NOT NULL REFERENCES "user" (id) ON DELETE CASCADE,
            book_id TEXT NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            mark TEXT NOT NULL,
            set_date TEXT NULL,
            changed_date TEXT NOT NULL,
            PRIMARY KEY (user_id, book_id, mark)
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_reading_mark_book_book ON reading_mark_book (book_id);
        """;

    /// <summary>
    /// What the users read and when (docs/stripwolf-api.md, "Reading history"); added in place before the first release and run on every
    /// open like <see cref="ConversionHistorySql"/>, so it must stay idempotent
    /// </summary>
    internal const string ReadingHistorySql = """
        -- one row per time a user read in a book: progress saved without a long pause in between
        CREATE TABLE IF NOT EXISTS reading_history (
            id TEXT PRIMARY KEY NOT NULL,
            user_id TEXT NOT NULL REFERENCES "user" (id) ON DELETE CASCADE,
            book_id TEXT NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            started_date TEXT NOT NULL,
            ended_date TEXT NOT NULL,
            from_page INTEGER NOT NULL,
            to_page INTEGER NOT NULL,
            completed INTEGER NOT NULL
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_reading_history_user ON reading_history (user_id, ended_date);
        CREATE INDEX IF NOT EXISTS ix_reading_history_book ON reading_history (book_id, user_id, ended_date);
        """;

    /// <summary>
    /// The damaged pages (docs/architecture.md, "Damaged pages"); added in place before the first release and run on every open like
    /// <see cref="ConversionHistorySql"/>, so it must stay idempotent
    /// </summary>
    internal const string DamagedPageSql = """
        -- a page whose bytes turned out to be damaged when it was read (the analysis reads only the start of each page)
        CREATE TABLE IF NOT EXISTS damaged_page (
            book_id TEXT NOT NULL REFERENCES book (id) ON DELETE CASCADE,
            number INTEGER NOT NULL,
            reason TEXT NOT NULL,
            found_date TEXT NOT NULL,
            PRIMARY KEY (book_id, number)
        ) WITHOUT ROWID;
        """;
}
