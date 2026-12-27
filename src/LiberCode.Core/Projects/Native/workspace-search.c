#define _GNU_SOURCE
#include <errno.h>
#include <dirent.h>
#include <signal.h>
#include <fcntl.h>
#include <linux/magic.h>
#include <stddef.h>
#include <stdio.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include <strings.h>
#include <sys/stat.h>
#include <sys/vfs.h>
#include <sys/sysmacros.h>
#include <inttypes.h>
#include <unistd.h>

enum { LIMIT=65536, MAX_PATH_BYTES=4095, MAX_COMPONENT_BYTES=255 };
#ifndef STATX_MNT_ID
#define STATX_MNT_ID 0x00001000U
static inline uint64_t statx_mnt_id(const struct statx *st) {
    /* Linux UAPI struct statx places stx_mnt_id at fixed byte offset 144 (0x90). */
    _Static_assert(offsetof(struct statx, stx_dev_minor) + 4 == 144, "unexpected struct statx offset");
    _Static_assert(sizeof(struct statx) >= 152, "unexpected struct statx size");
    uint64_t id;
    memcpy(&id, (const unsigned char *)st + 144, sizeof id);
    return id;
}
#else
static inline uint64_t statx_mnt_id(const struct statx *st) {
    return st->stx_mnt_id;
}
#endif
#define MASK (STATX_BASIC_STATS | STATX_MNT_ID)
static int utf8(const unsigned char *s) {
    while (*s) {
        uint32_t cp=*s++; unsigned n=0; uint32_t min=0;
        if (cp < 0x80) continue;
        if (cp >= 0xc2 && cp <= 0xdf) { cp &= 31; n=1; min=0x80; }
        else if (cp >= 0xe0 && cp <= 0xef) { cp &= 15; n=2; min=0x800; }
        else if (cp >= 0xf0 && cp <= 0xf4) { cp &= 7; n=3; min=0x10000; }
        else return 0;
        while (n--) { if ((*s & 0xc0)!=0x80) return 0; cp=(cp<<6)|(*s++&63); }
        if (cp<min || cp>0x10ffff || (cp>=0xd800 && cp<=0xdfff)) return 0;
    }
    return 1;
}
/* Takes ownership of start. Final may be file only for a nonempty relative path. */
static int walk(int start, const char *path, int file) {
    while (*path) {
        const char *slash=strchr(path,'/');
        size_t n=slash ? (size_t)(slash-path) : strlen(path);
        char part[MAX_COMPONENT_BYTES+1];
        if (!n || n>MAX_COMPONENT_BYTES || (slash && slash[1]=='\0') ||
            (n==1 && path[0]=='.') || (n==2 && path[0]=='.' && path[1]=='.')) {
            close(start); errno=EINVAL; return -1;
        }
        memcpy(part,path,n); part[n]='\0';
        int next=openat(start,part,O_PATH|O_NOFOLLOW|O_CLOEXEC|
                        ((slash || !file) ? O_DIRECTORY : 0));
        int err=errno; close(start); start=next;
        if (next<0) { errno=err; return -1; }
        if (!slash) break;
        path=slash+1;
    }
    return start;
}
static int regular(int fd, struct statx *st) {
    return statx(fd,"",AT_EMPTY_PATH|AT_STATX_DONT_SYNC,MASK,st)==0 &&
           (st->stx_mask & MASK)==MASK && (st->stx_mode & S_IFMT)==S_IFREG;
}
static int equal(const struct statx *a,const struct statx *b) {
    return a->stx_ino==b->stx_ino && a->stx_dev_major==b->stx_dev_major &&
           a->stx_dev_minor==b->stx_dev_minor && statx_mnt_id(a)==statx_mnt_id(b) &&
           a->stx_size==b->stx_size &&
           a->stx_mtime.tv_sec==b->stx_mtime.tv_sec &&
           a->stx_mtime.tv_nsec==b->stx_mtime.tv_nsec &&
           a->stx_ctime.tv_sec==b->stx_ctime.tv_sec &&
           a->stx_ctime.tv_nsec==b->stx_ctime.tv_nsec;
}
/* CLI: --read ROOT REL (raw), --read-identity ROOT REL DEV:INO, --scan ROOT.
 * Scan is repeated uint32 LE path-length, uint32 LE body-length, then UTF8
 * root-relative path bytes and raw body bytes. Terminal record: 0,status (0
 * traversal complete; 1 budget/I/O/race made it incomplete). The explicit
 * --scan-with-ignore-observation ROOT command uses the exact same scan and
 * body records, but adds terminal status bit 1 (value 2) when an observed
 * literal .ignore entry was not securely emitted. No new paths or body bytes
 * are returned and legacy --scan status remains unchanged. Exit 0 only if a
 * terminal record was flushed; any nonzero exit invalidates the stream.
 */
enum { ENTRY_MAX=4096, DEPTH_MAX=16, FILE_MAX=512, TOTAL_MAX=8*1024*1024 };
struct scan {
    int procfd, entries, files, status, stop, unknown_ignore;
    uint64_t mount;
    size_t total, attempted;
    unsigned char bytes[LIMIT+1];
};
static int proc_fd(void) {
    struct statfs vfs;
    int proc=open("/proc",O_PATH|O_DIRECTORY|O_NOFOLLOW|O_CLOEXEC);
    if (proc<0) return -1;
    if (fstatfs(proc,&vfs)<0 || vfs.f_type!=PROC_SUPER_MAGIC) { close(proc); return -1; }
    int self=openat(proc,"self",O_PATH|O_DIRECTORY|O_CLOEXEC);
    close(proc);
    if (self<0) return -1;
    if (fstatfs(self,&vfs)<0 || vfs.f_type!=PROC_SUPER_MAGIC) { close(self); return -1; }
    int fd=walk(self,"fd",0);
    if (fd<0) return -1;
    if (fstatfs(fd,&vfs)<0 || vfs.f_type!=PROC_SUPER_MAGIC) { close(fd); return -1; }
    return fd;
}
static int metadata(int fd, struct statx *st) {
    return statx(fd,"",AT_EMPTY_PATH|AT_STATX_DONT_SYNC,MASK,st)==0 &&
           (st->stx_mask & MASK)==MASK;
}
static int snapshot(struct scan *state,int probe,const struct statx *before,size_t *count) {
    struct statx opened,after; size_t used=0;
    if (before->stx_size>LIMIT || before->stx_nlink!=1) return 0;
    char entry[32];
    int k=snprintf(entry,sizeof entry,"%d",probe);
    if (k<=0 || (size_t)k>=sizeof entry) return 0;
    int file=openat(state->procfd,entry,O_RDONLY|O_NONBLOCK|O_CLOEXEC);
    if (file<0) return 0;
    if (!regular(file,&opened) || opened.stx_nlink!=1 || !equal(before,&opened)) { close(file); return 0; }
    size_t bound=(size_t)opened.stx_size+1;
    if (bound>TOTAL_MAX-state->attempted) { close(file); state->stop=1; return 0; }
    while (used<bound) {
        ssize_t n=read(file,state->bytes+used,bound-used);
        if (n<0 && errno==EINTR) continue;
        if (n<0) { close(file); return 0; }
        if (!n) break;
        used+=(size_t)n; state->attempted+=(size_t)n;
    }
    int ok=used<=LIMIT && used==opened.stx_size && regular(file,&after) &&
           after.stx_nlink==1 && equal(&opened,&after);
    close(file);
    if (ok) *count=used;
    return ok;
}
static int emit(uint32_t n,uint32_t body,const char *name,const unsigned char *bytes) {
    unsigned char header[8];
    for (unsigned i=0;i<4;++i) { header[i]=(unsigned char)(n>>(8*i)); header[4+i]=(unsigned char)(body>>(8*i)); }
    return fwrite(header,1,8,stdout)==8 &&
           (!n || (fwrite(name,1,n,stdout)==n && fwrite(bytes,1,body,stdout)==body));
}
static int skip_name(const char *name) {
    return !strcmp(name,".") || !strcmp(name,"..") || !strcasecmp(name,".git");
}
static int scan_dir(struct scan *state,int pinned,char *path,size_t prefix,unsigned depth) {
    if (depth>=DEPTH_MAX) { state->status=1; return 1; }
    int reader=openat(pinned,".",O_RDONLY|O_DIRECTORY|O_NOFOLLOW|O_NONBLOCK|O_CLOEXEC);
    if (reader<0) { state->status=1; return 1; }
    DIR *dir=fdopendir(reader);
    if (!dir) { close(reader); state->status=1; return 1; }
    int ok=1;
    while (!state->stop) {
        errno=0;
        struct dirent *e=readdir(dir);
        if (!e) { if (errno) state->status=1; break; }
        const char *name=e->d_name;
        if (!strcmp(name,".") || !strcmp(name,"..")) continue;
        const int ignore_leaf=!strcmp(name,".ignore");
        if (++state->entries>ENTRY_MAX) {
            state->status=state->stop=1;
            if (ignore_leaf) state->unknown_ignore=1;
            break;
        }
        if (skip_name(name) || !utf8((const unsigned char *)name)) continue;
        size_t n=strlen(name), end=prefix+(prefix!=0)+n;
        if (!n || n>MAX_COMPONENT_BYTES || end>MAX_PATH_BYTES) {
            state->status=1;
            if (ignore_leaf) state->unknown_ignore=1;
            continue;
        }
        if (prefix) path[prefix]='/';
        memcpy(path+prefix+(prefix!=0),name,n+1);
        int probe=openat(pinned,name,O_PATH|O_NOFOLLOW|O_CLOEXEC);
        struct statx st;
        if (probe<0) {
            state->status=1;
            if (ignore_leaf) state->unknown_ignore=1;
            continue;
        }
        int emitted=0;
        if (!metadata(probe,&st)) state->status=1;
        else if (statx_mnt_id(&st)!=state->mount) { /* Excluded mount boundary. */ }
        else if ((st.stx_mode&S_IFMT)==S_IFDIR)
            ok=scan_dir(state,probe,path,end,depth+1);
        else if ((st.stx_mode&S_IFMT)==S_IFREG && st.stx_nlink==1) {
            size_t used;
            if (st.stx_size>LIMIT) state->status=1;
            else if (state->files>=FILE_MAX || st.stx_size>TOTAL_MAX-state->total)
                state->status=state->stop=1;
            else if (!snapshot(state,probe,&st,&used)) state->status=1;
            else {
                ++state->files; state->total+=used;
                ok=emit((uint32_t)end,(uint32_t)used,path,state->bytes);
                emitted=ok;
            }
        }
        // The exact literal name was observed using the normal directory
        // enumeration and O_PATH probe. Never read a rejected rule to learn
        // its contents, recurse through a link, or change other scan status.
        if (ignore_leaf && !emitted) state->unknown_ignore=1;
        close(probe);
        if (!ok) break;
    }
    if (closedir(dir)<0) state->status=1;
    return ok;
}
/* Resolve read target without crossing any mount below the authenticated root. */
static int read_probe(int anchor,const char *p,uint64_t mount) {
    int parent=dup(anchor);
    if (parent<0) return -1;
    for (;;) {
        const char *slash=strchr(p,'/');
        size_t n=slash ? (size_t)(slash-p) : strlen(p);
        char name[MAX_COMPONENT_BYTES+1]; struct statx st;
        if (!n || n>MAX_COMPONENT_BYTES) { close(parent); return -1; }
        memcpy(name,p,n); name[n]='\0';
        if (skip_name(name)) { close(parent); return -1; }
        int fd=openat(parent,name,O_PATH|O_CLOEXEC|O_NOFOLLOW|(slash?O_DIRECTORY:0));
        close(parent);
        if (fd<0) return -1;
        if (!metadata(fd,&st) || statx_mnt_id(&st)!=mount) { close(fd); return -1; }
        if (!slash) return fd;
        parent=fd; p=slash+1;
    }
}
/* Fixed-cap document revision protocol. Root and containing-directory identity
 * are pinned, but a securely reopened regular leaf can be replaced. */
enum { DOCX_LIMIT=16*1024*1024, DOCX_ID_LIMIT=255 };
static int directory_id(int fd,char *out,size_t size) {
    struct statx st;
    unsigned mask=MASK|STATX_BTIME;
    if (statx(fd,"",AT_EMPTY_PATH|AT_STATX_DONT_SYNC,mask,&st)<0 ||
        (st.stx_mask&mask)!=mask || !S_ISDIR(st.stx_mode)) return 0;
    int n=snprintf(out,size,"%u:%u:%ju:%ju:%jd:%u",st.stx_dev_major,st.stx_dev_minor,
        (uintmax_t)st.stx_ino,(uintmax_t)statx_mnt_id(&st),
        (intmax_t)st.stx_btime.tv_sec,st.stx_btime.tv_nsec);
    return n>0 && (size_t)n<size;
}
static int docx_parent(int root,const char *relative,uint64_t mount,const char **leaf) {
    const char *slash=strrchr(relative,'/');
    *leaf=slash ? slash+1 : relative;
    if (!**leaf || strlen(*leaf)>MAX_COMPONENT_BYTES || skip_name(*leaf)) return -1;
    if (!slash) return dup(root);
    char prefix[MAX_PATH_BYTES+1]; size_t n=(size_t)(slash-relative);
    memcpy(prefix,relative,n); prefix[n]='\0';
    return read_probe(root,prefix,mount);
}
static int read_docx(struct scan *state,int root,const char *absolute,const char *relative,const char *expected) {
    int rc=4,parent=-1,probe=-1,fd=-1,current_root=-1,current_parent=-1,current_leaf=-1;
    unsigned char *bytes=NULL;
    struct statx before,opened,after,current;
    const char *leaf;
    char token[DOCX_ID_LIMIT+1], current_token[DOCX_ID_LIMIT+1], entry[32];
    parent=docx_parent(root,relative,state->mount,&leaf);
    if (parent<0 || !directory_id(root,token,sizeof token)) goto done;
    size_t n=strlen(token); token[n++]='/';
    if (!directory_id(parent,token+n,sizeof token-n) || (expected && strcmp(expected,token))) goto done;
    probe=openat(parent,leaf,O_PATH|O_NOFOLLOW|O_CLOEXEC);
    if (probe<0 || !regular(probe,&before) || before.stx_nlink!=1 ||
        statx_mnt_id(&before)!=state->mount || before.stx_size==0 || before.stx_size>DOCX_LIMIT) goto done;
    int printed=snprintf(entry,sizeof entry,"%d",probe);
    if (printed<=0 || (size_t)printed>=sizeof entry) goto done;
    fd=openat(state->procfd,entry,O_RDONLY|O_NONBLOCK|O_CLOEXEC);
    if (fd<0 || !regular(fd,&opened) || opened.stx_nlink!=1 || !equal(&before,&opened)) goto done;
    size_t bound=(size_t)opened.stx_size+1, used=0;
    bytes=malloc(bound);
    if (!bytes) goto done;
    while (used<bound) {
        ssize_t got=read(fd,bytes+used,bound-used);
        if (got<0 && errno==EINTR) continue;
        if (got<0) goto done;
        if (!got) break;
        used+=(size_t)got;
    }
    if (used!=opened.stx_size || !regular(fd,&after) || after.stx_nlink!=1 || !equal(&opened,&after)) goto done;
    int base=open("/",O_PATH|O_DIRECTORY|O_NOFOLLOW|O_CLOEXEC);
    if (base<0) goto done;
    current_root=walk(base,absolute+1,0);
    if (current_root<0 || !directory_id(current_root,current_token,sizeof current_token)) goto done;
    n=strlen(current_token); current_token[n++]='/';
    current_parent=docx_parent(current_root,relative,state->mount,&leaf);
    if (current_parent<0 || !directory_id(current_parent,current_token+n,sizeof current_token-n) ||
        strcmp(token,current_token)) goto done;
    current_leaf=openat(current_parent,leaf,O_PATH|O_NOFOLLOW|O_CLOEXEC);
    if (current_leaf<0 || !regular(current_leaf,&current) || current.stx_nlink!=1 || !equal(&after,&current)) goto done;
    rc=emit((uint32_t)strlen(token),(uint32_t)used,token,bytes) && fflush(stdout)==0 ? 0 : 5;
done:
    free(bytes);
    if (current_leaf>=0) close(current_leaf);
    if (current_parent>=0) close(current_parent);
    if (current_root>=0) close(current_root);
    if (fd>=0) close(fd);
    if (probe>=0) close(probe);
    if (parent>=0) close(parent);
    return rc;
}
/* One fixed, explicitly disclosed local import metadata read. No generic
 * .git path is admitted, no config interpretation or external read occurs. */
enum { ORIGIN_CONFIG_LIMIT=16384 };
static int import_git_dir(int root,uint64_t mount) {
    struct statx st;
    int git=openat(root,".git",O_PATH|O_DIRECTORY|O_NOFOLLOW|O_CLOEXEC);
    if (git<0) return -1;
    if (!metadata(git,&st) || statx_mnt_id(&st)!=mount) { close(git); return -1; }
    const char *names[]={"HEAD","objects","refs"};
    for (int i=0;i<3;++i) {
        int fd=openat(git,names[i],O_PATH|O_NOFOLLOW|O_CLOEXEC|(i?O_DIRECTORY:0));
        int ok=fd>=0 && metadata(fd,&st) && statx_mnt_id(&st)==mount &&
            (i?S_ISDIR(st.stx_mode):S_ISREG(st.stx_mode));
        if (fd>=0) close(fd);
        if (!ok) { close(git); return -1; }
    }
    return git;
}
static int import_ascii_alnum(unsigned char ch) {
    return (ch>='a' && ch<='z') || (ch>='A' && ch<='Z') || (ch>='0' && ch<='9');
}
static char *import_trim(char *s) {
    while (*s==' ' || *s=='\t' || *s=='\r') ++s;
    size_t n=strlen(s);
    while (n && (s[n-1]==' ' || s[n-1]=='\t' || s[n-1]=='\r')) s[--n]='\0';
    return s;
}
static int import_key(const char *s) {
    if (!*s) return 0;
    for (;*s;++s) if (!import_ascii_alnum((unsigned char)*s) && *s!='-') return 0;
    return 1;
}
static int import_https_origin(const char *url) {
    if (strlen(url)>2048 || strncmp(url,"https://",8)) return 0;
    const char *host=url+8,*path=strchr(host,'/');
    if (!path || path==host) return 0;
    const char *port=memchr(host,':',(size_t)(path-host));
    const char *host_end=port?port:path, *label=host;
    for (const char *p=host;p<=host_end;++p) {
        if (p==host_end || *p=='.') {
            if (p==label || !import_ascii_alnum((unsigned char)*label) ||
                !import_ascii_alnum((unsigned char)p[-1])) return 0;
            label=p+1;
        } else if (!import_ascii_alnum((unsigned char)*p) && *p!='-') return 0;
    }
    if (port) {
        if (port+1==path || path-port>6 || (port[1]=='0' && port+2!=path)) return 0;
        unsigned value=0;
        for (const char *p=port+1;p<path;++p) {
            if (*p<'0' || *p>'9') return 0;
            value=value*10+(unsigned)(*p-'0');
        }
        if (!value || value>65535) return 0;
    }
    unsigned segments=0;
    const char *part=path+1;
    for (const char *p=part;;++p) {
        if (*p=='/' || !*p) {
            size_t n=(size_t)(p-part);
            if (!n || (n==1 && part[0]=='.') || (n==2 && part[0]=='.' && part[1]=='.')) return 0;
            ++segments;
            if (!*p) break;
            part=p+1;
        } else if (!import_ascii_alnum((unsigned char)*p) && *p!='.' && *p!='_' && *p!='-') return 0;
    }
    return segments>=2;
}
/* Interpret only the strict ordinary literal syntax. Never forward unrelated
 * config fields, credentials, include paths, or helper/rewrite expressions. */
static const char *import_origin_projection(unsigned char *bytes,size_t used) {
    for (size_t i=0;i<used;++i)
        if ((bytes[i]<32 && bytes[i]!=9 && bytes[i]!=10 && bytes[i]!=13) || bytes[i]>=127) return NULL;
    bytes[used]=0;
    char *cursor=(char *)bytes,*line,*url=NULL;
    int have_section=0,in_origin=0,seen_origin=0;
    while ((line=strsep(&cursor,"\n"))!=NULL) {
        char *text=import_trim(line);
        if (!*text || *text=='#' || *text==';') continue;
        if (strchr(text,'\\') || strchr(text,'\r')) return NULL;
        if (*text=='[') {
            size_t n=strlen(text);
            if (n<3 || text[n-1]!=']') return NULL;
            text[n-1]=0;
            char *name=import_trim(text+1),*sub=strchr(name,' ');
            if (sub) { *sub++=0; sub=import_trim(sub); }
            if (!import_key(name) || !strcasecmp(name,"include") ||
                !strcasecmp(name,"includeIf") || !strcasecmp(name,"url")) return NULL;
            if (sub) {
                size_t nsub=strlen(sub);
                if (nsub<2 || sub[0]!='"' || sub[nsub-1]!='"') return NULL;
                sub[nsub-1]=0;
                if (strchr(sub+1,'"')) return NULL;
                ++sub;
            }
            in_origin=!strcasecmp(name,"remote") && sub && !strcmp(sub,"origin");
            if (!strcasecmp(name,"remote") && sub && !strcasecmp(sub,"origin") && !in_origin) return NULL;
            if (in_origin && seen_origin) return NULL;
            if (in_origin) seen_origin=1;
            have_section=1;
        } else {
            char *equals=strchr(text,'=');
            if (!have_section || !equals) return NULL;
            *equals++=0;
            char *key=import_trim(text);
            if (!import_key(key)) return NULL;
            if (in_origin && !strcasecmp(key,"url")) {
                if (url) return NULL;
                url=import_trim(equals);
            }
        }
    }
    return url && import_https_origin(url) ? url : NULL;
}
static int read_import_origin_config(struct scan *state,int root,const char *absolute) {
    int rc=4, git=-1, probe=-1, current_root=-1, current_git=-1, current_leaf=-1;
    struct statx before,current;
    char root_id[DOCX_ID_LIMIT+1],git_id[DOCX_ID_LIMIT+1],check[DOCX_ID_LIMIT+1];
    size_t used;
    if (!directory_id(root,root_id,sizeof root_id)) goto done;
    // Only actual absence at the pinned ordinary root qualifies as Other.
    // A gitfile, symlink, permission failure, broken repository, or race is
    // unknown and stays an independently selectable leaf.
    int marker=openat(root,".git",O_PATH|O_NOFOLLOW|O_CLOEXEC);
    if (marker<0) {
        if (errno!=ENOENT) goto done;
        int base=open("/",O_PATH|O_DIRECTORY|O_NOFOLLOW|O_CLOEXEC);
        if (base<0) goto done;
        current_root=walk(base,absolute+1,0);
        if (current_root<0 || !directory_id(current_root,check,sizeof check) || strcmp(root_id,check)) goto done;
        marker=openat(current_root,".git",O_PATH|O_NOFOLLOW|O_CLOEXEC);
        if (marker>=0) { close(marker); goto done; }
        if (errno!=ENOENT) goto done;
        rc=fputs("OTHER\n",stdout)>=0 && fflush(stdout)==0 ? 0 : 5;
        goto done;
    }
    close(marker);
    git=import_git_dir(root,state->mount);
    if (git<0 || !directory_id(git,git_id,sizeof git_id)) goto done;
    probe=openat(git,"config",O_PATH|O_NOFOLLOW|O_CLOEXEC);
    if (probe<0 || !regular(probe,&before) || before.stx_nlink!=1 ||
        statx_mnt_id(&before)!=state->mount || before.stx_size==0 ||
        before.stx_size>ORIGIN_CONFIG_LIMIT || !snapshot(state,probe,&before,&used)) goto done;
    int base=open("/",O_PATH|O_DIRECTORY|O_NOFOLLOW|O_CLOEXEC);
    if (base<0) goto done;
    current_root=walk(base,absolute+1,0);
    if (current_root<0 || !directory_id(current_root,check,sizeof check) || strcmp(root_id,check)) goto done;
    current_git=import_git_dir(current_root,state->mount);
    if (current_git<0 || !directory_id(current_git,check,sizeof check) || strcmp(git_id,check)) goto done;
    current_leaf=openat(current_git,"config",O_PATH|O_NOFOLLOW|O_CLOEXEC);
    if (current_leaf<0 || !regular(current_leaf,&current) || current.stx_nlink!=1 || !equal(&before,&current)) goto done;
    const char *origin=import_origin_projection(state->bytes,used);
    if (!origin) goto done;
    rc=fputs("[remote \"origin\"]\nurl = ",stdout)>=0 && fputs(origin,stdout)>=0 &&
        fputc('\n',stdout)!=EOF && fflush(stdout)==0 ? 0 : 5;
done:
    if (current_leaf>=0) close(current_leaf);
    if (current_git>=0) close(current_git);
    if (current_root>=0) close(current_root);
    if (probe>=0) close(probe);
    if (git>=0) close(git);
    return rc;
}
/* Only the two fixed local project metadata names. Portable fstat on pinned O_PATH
 * descriptors protects old Linux kernels too: no file is opened for data
 * before its type is known. Preserve stable regular hardlinks and an explicitly
 * chosen root directory (which may itself be a symlink). A config leaf link
 * may point only to a simple relative path within that pinned root. */
enum { PROJECT_CONFIG_LIMIT=128*1024, CONFIG_ABSENT=6, CONFIG_TOO_LARGE=7,
       CONFIG_SPECIAL=8, CONFIG_REFUSED=9 };
struct config_route {
    int root,leaf,target,linked;
    struct stat root_stat, leaf_stat, target_stat;
    char relative[MAX_PATH_BYTES+1];
};
static int config_same_node(const struct stat *a,const struct stat *b) {
    return a->st_dev==b->st_dev && a->st_ino==b->st_ino &&
           (a->st_mode&S_IFMT)==(b->st_mode&S_IFMT);
}
static int config_same_stamp(const struct stat *a,const struct stat *b) {
    return config_same_node(a,b) && a->st_mode==b->st_mode &&
           a->st_nlink==b->st_nlink && a->st_size==b->st_size &&
           a->st_mtim.tv_sec==b->st_mtim.tv_sec && a->st_mtim.tv_nsec==b->st_mtim.tv_nsec &&
           a->st_ctim.tv_sec==b->st_ctim.tv_sec && a->st_ctim.tv_nsec==b->st_ctim.tv_nsec;
}
static void config_close(struct config_route *r) {
    if (r->target>=0 && r->target!=r->leaf) close(r->target);
    if (r->leaf>=0) close(r->leaf);
    if (r->root>=0) close(r->root);
}
/* Mount IDs are an additional witness on kernels exposing them, not a
 * precondition for the fixed ordinary named config on older kernels. */
static int config_mount_id(int fd,uint64_t *id) {
    struct statx st;
    if (statx(fd,"",AT_EMPTY_PATH|AT_STATX_DONT_SYNC,STATX_MNT_ID,&st)<0 ||
        (st.stx_mask&STATX_MNT_ID)!=STATX_MNT_ID) return 0;
    *id=statx_mnt_id(&st);
    return 1;
}
static int config_inside_mount(int root,int target,const struct stat *root_stat,const struct stat *target_stat) {
    uint64_t anchor,leaf;
    if (root_stat->st_dev!=target_stat->st_dev) return 0;
    return !config_mount_id(root,&anchor) ||
           (config_mount_id(target,&leaf) && anchor==leaf);
}
/* New metadata must not inherit the legacy config's compatibility fallback.
 * Both descriptors need a positive mount-ID observation; a same-device bind
 * mount can otherwise make a literal root name read an external inode. */
static int config_strict_mount(int first,int second,const struct stat *a,const struct stat *b) {
    uint64_t first_id,second_id;
    return a->st_dev==b->st_dev && config_mount_id(first,&first_id) &&
           config_mount_id(second,&second_id) && first_id==second_id;
}
static int config_walk_link(int root,const struct stat *root_stat,const char *path) {
    if (!*path || *path=='/' || strlen(path)>MAX_PATH_BYTES || !utf8((const unsigned char *)path)) return -1;
    for (const unsigned char *p=(const unsigned char *)path;*p;++p)
        if (*p<32 || *p==127 || *p=='\\') return -1;
    int parent=dup(root);
    if (parent<0) return -1;
    unsigned depth=0;
    for (;;) {
        const char *slash=strchr(path,'/');
        size_t n=slash ? (size_t)(slash-path) : strlen(path);
        char name[MAX_COMPONENT_BYTES+1]; struct stat st;
        if (!n || n>MAX_COMPONENT_BYTES || ++depth>16) { close(parent); return -1; }
        if (n==1 && path[0]=='.' && slash) { path=slash+1; continue; }
        memcpy(name,path,n); name[n]='\0';
        // No outward/dotdot, metadata namespace, nested symlink or ambiguous
        // path resolution. A one-step in-root config link is sufficient.
        if (skip_name(name)) { close(parent); return -1; }
        int fd=openat(parent,name,O_PATH|O_NOFOLLOW|O_CLOEXEC|(slash?O_DIRECTORY:0));
        close(parent);
        if (fd<0) return -1;
        if (fstat(fd,&st)<0 || S_ISLNK(st.st_mode) ||
            !config_inside_mount(root,fd,root_stat,&st)) { close(fd); return -1; }
        if (!slash) return fd;
        parent=fd; path=slash+1;
    }
}
static int config_open(const char *absolute,const char *name,int allow_link,struct config_route *r) {
    memset(r,0,sizeof *r); r->root=r->leaf=r->target=-1;
    r->root=open(absolute,O_PATH|O_DIRECTORY|O_CLOEXEC);
    if (r->root<0) return errno==ENOENT || errno==ENOTDIR ? CONFIG_ABSENT : CONFIG_REFUSED;
    if (fstat(r->root,&r->root_stat)<0 || !S_ISDIR(r->root_stat.st_mode)) return CONFIG_REFUSED;
    r->leaf=openat(r->root,name,O_PATH|O_NOFOLLOW|O_CLOEXEC);
    if (r->leaf<0) return errno==ENOENT ? CONFIG_ABSENT : CONFIG_REFUSED;
    if (fstat(r->leaf,&r->leaf_stat)<0) return CONFIG_REFUSED;
    if (S_ISLNK(r->leaf_stat.st_mode)) {
        // Newly observed .gitmodules is fixed literal metadata, not a
        // newly authorized linked path. Legacy t3.json keeps its own rule.
        if (!allow_link) return CONFIG_REFUSED;
        ssize_t n=readlinkat(r->leaf,"",r->relative,sizeof r->relative);
        if (n<=0 || (size_t)n>=sizeof r->relative) return CONFIG_REFUSED;
        r->relative[n]='\0';
        r->linked=1;
        r->target=config_walk_link(r->root,&r->root_stat,r->relative);
        if (r->target<0 || fstat(r->target,&r->target_stat)<0) return CONFIG_REFUSED;
    } else {
        r->target=r->leaf;
        r->target_stat=r->leaf_stat;
        if (!(allow_link ? config_inside_mount(r->root,r->target,&r->root_stat,&r->target_stat) :
              config_strict_mount(r->root,r->target,&r->root_stat,&r->target_stat))) return CONFIG_REFUSED;
    }
    if (!S_ISREG(r->target_stat.st_mode)) return CONFIG_SPECIAL;
    if (r->target_stat.st_nlink<1 || (!allow_link && r->target_stat.st_nlink!=1) ||
        r->target_stat.st_size<0) return CONFIG_REFUSED;
    if (r->target_stat.st_size>PROJECT_CONFIG_LIMIT) return CONFIG_TOO_LARGE;
    return 0;
}
static int config_current(const char *absolute,const char *name,int allow_link,
                          const struct config_route *original,int status) {
    struct config_route current;
    int current_status=config_open(absolute,name,allow_link,&current);
    int ok=current_status==status &&
           ((original->root<0 && current.root<0) ||
            (original->root>=0 && current.root>=0 && config_same_node(&original->root_stat,&current.root_stat))) &&
           ((original->leaf<0 && current.leaf<0) ||
            (original->leaf>=0 && current.leaf>=0 && config_same_stamp(&original->leaf_stat,&current.leaf_stat))) &&
           original->linked==current.linked && !strcmp(original->relative,current.relative) &&
           ((original->target<0 && current.target<0) ||
            (original->target>=0 && current.target>=0 && config_same_stamp(&original->target_stat,&current.target_stat)));
    /* Re-observe the exact mount on a successful new-metadata route too,
     * not just the inode/stamp (which a bind mount may preserve). */
    if (ok && !allow_link && !status)
        ok=config_strict_mount(original->root,current.root,&original->root_stat,&current.root_stat) &&
           config_strict_mount(original->target,current.target,&original->target_stat,&current.target_stat);
    config_close(&current);
    return ok;
}
static int read_project_metadata(const char *absolute,const char *name,int allow_link) {
    struct config_route route;
    int status=config_open(absolute,name,allow_link,&route),rc=CONFIG_REFUSED,proc=-1,fd=-1;
    unsigned char *bytes=NULL;
    struct stat opened,after;
    if (status) {
        if (status!=CONFIG_REFUSED && config_current(absolute,name,allow_link,&route,status)) rc=status;
        goto done;
    }
    proc=proc_fd();
    if (proc<0) goto done;
    char entry[32];
    int printed=snprintf(entry,sizeof entry,"%d",route.target);
    if (printed<=0 || (size_t)printed>=sizeof entry) goto done;
    fd=openat(proc,entry,O_RDONLY|O_NONBLOCK|O_CLOEXEC);
    if (fd<0 || fstat(fd,&opened)<0 || !S_ISREG(opened.st_mode) ||
        !config_same_stamp(&route.target_stat,&opened) ||
        (!allow_link && !config_strict_mount(route.target,fd,&route.target_stat,&opened))) goto done;
    size_t bound=(size_t)opened.st_size+1,used=0;
    bytes=malloc(bound);
    if (!bytes) goto done;
    while (used<bound) {
        ssize_t got=read(fd,bytes+used,bound-used);
        if (got<0 && errno==EINTR) continue;
        if (got<0) goto done;
        if (!got) break;
        used+=(size_t)got;
    }
    if (used!=(size_t)opened.st_size || fstat(fd,&after)<0 ||
        !config_same_stamp(&opened,&after) ||
        (!allow_link && !config_strict_mount(route.target,fd,&route.target_stat,&after)) ||
        !config_current(absolute,name,allow_link,&route,0)) goto done;
    rc=fwrite(bytes,1,used,stdout)==used && fflush(stdout)==0 ? 0 : 5;
done:
    free(bytes);
    if (fd>=0) close(fd);
    if (proc>=0) close(proc);
    config_close(&route);
    return rc;
}
/* Metadata-only observation for one newly recognized leading-space literal
 * editor workspace directory. No arbitrary file path, content read, symlink
 * traversal or returned path: only an ordinary/repository disposition. */
enum { WORKSPACE_LITERAL_DEPTH=16, WORKSPACE_LITERAL_REPOSITORY=10 };
struct workspace_literal_route {
    int fd[WORKSPACE_LITERAL_DEPTH+1],marker;
    struct stat node[WORKSPACE_LITERAL_DEPTH+1],marker_stat;
    unsigned count;
};
static void workspace_literal_close(struct workspace_literal_route *r) {
    if (r->marker>=0) close(r->marker);
    for (unsigned i=0;i<r->count;++i) close(r->fd[i]);
}
/* The caller rejects outer whitespace after lexical resolution. Mirror the
 * .NET char.IsWhiteSpace / Trim set on the terminal Unicode scalar here too,
 * rather than granting direct callers a broader literal-name class. Internal
 * components may still contain ordinary spaces. Input UTF-8 is validated. */
static int workspace_literal_trailing_space(const char *path) {
    const unsigned char *end=(const unsigned char *)path+strlen(path),*p=end-1;
    while ((*p&0xc0)==0x80) --p;
    uint32_t cp=*p;
    if (cp>=0x80) {
        cp&=cp<0xe0 ? 31u : cp<0xf0 ? 15u : 7u;
        while (++p<end) cp=(cp<<6)|(*p&63u);
    }
    return (cp>=0x09 && cp<=0x0d) || cp==0x20 || cp==0x85 || cp==0xa0 || cp==0x1680 ||
           (cp>=0x2000 && cp<=0x200a) || cp==0x2028 || cp==0x2029 ||
           cp==0x202f || cp==0x205f || cp==0x3000;
}
static int workspace_literal_relative(const char *path) {
    if (path[0]!=' ' || strlen(path)>MAX_PATH_BYTES || !utf8((const unsigned char *)path) ||
        workspace_literal_trailing_space(path)) return 0;
    unsigned depth=0;
    for (;;) {
        const char *slash=strchr(path,'/');
        size_t n=slash ? (size_t)(slash-path) : strlen(path);
        if (!n || n>MAX_COMPONENT_BYTES || ++depth>WORKSPACE_LITERAL_DEPTH ||
            (n==1 && path[0]=='.') || (n==2 && path[0]=='.' && path[1]=='.') ||
            (n==4 && !strncasecmp(path,".git",4))) return 0;
        for (size_t i=0;i<n;++i) {
            unsigned char c=(unsigned char)path[i];
            if (c<32 || c==127 || c=='\\' ||
                (c==0xc2 && i+1<n && (unsigned char)path[i+1]>=0x80 && (unsigned char)path[i+1]<=0x9f) ||
                (c==0xef && i+2<n && (unsigned char)path[i+1]==0xbf && (unsigned char)path[i+2]==0xbd))
                return 0;
        }
        if (!slash) return 1;
        path=slash+1;
    }
}
static int workspace_literal_open(const char *absolute,const char *path,struct workspace_literal_route *r) {
    memset(r,0,sizeof *r); r->marker=-1;
    // The user's explicitly selected root spelling may itself be an alias,
    // exactly as the existing fixed project metadata reader permits.
    int fd=open(absolute,O_PATH|O_DIRECTORY|O_CLOEXEC);
    if (fd<0) return 0;
    r->fd[r->count++]=fd;
    uint64_t mount;
    if (fstat(fd,&r->node[0])<0 || !S_ISDIR(r->node[0].st_mode) || !config_mount_id(fd,&mount)) return 0;
    for (;;) {
        const char *slash=strchr(path,'/');
        size_t n=slash ? (size_t)(slash-path) : strlen(path);
        char part[MAX_COMPONENT_BYTES+1];
        memcpy(part,path,n); part[n]='\0';
        fd=openat(r->fd[r->count-1],part,O_PATH|O_NOFOLLOW|O_DIRECTORY|O_CLOEXEC);
        if (fd<0) return 0;
        unsigned i=r->count++;
        r->fd[i]=fd;
        if (fstat(fd,&r->node[i])<0 || !S_ISDIR(r->node[i].st_mode) ||
            !config_strict_mount(r->fd[0],fd,&r->node[0],&r->node[i])) return 0;
        if (!slash) break;
        path=slash+1;
    }
    // Existing repository classification is metadata only. A linked .git
    // file may identify a checkout, but never follow or read its contents.
    r->marker=openat(fd,".git",O_PATH|O_NOFOLLOW|O_CLOEXEC);
    if (r->marker<0) return errno==ENOENT;
    return fstat(r->marker,&r->marker_stat)==0 &&
           (S_ISDIR(r->marker_stat.st_mode) || S_ISREG(r->marker_stat.st_mode)) &&
           config_strict_mount(r->fd[0],r->marker,&r->node[0],&r->marker_stat);
}
static int observe_workspace_literal(const char *absolute,const char *relative) {
    struct workspace_literal_route first,second;
    int rc=CONFIG_REFUSED;
    if (!workspace_literal_relative(relative)) return CONFIG_REFUSED;
    if (!workspace_literal_open(absolute,relative,&first)) { workspace_literal_close(&first); return rc; }
    int ok=workspace_literal_open(absolute,relative,&second) && first.count==second.count;
    // Hold all original directory descriptors through the second exact named
    // walk so a replacement inode cannot be recycled into positive evidence.
    for (unsigned i=0;ok && i<first.count;++i)
        ok=config_same_node(&first.node[i],&second.node[i]) &&
           config_strict_mount(first.fd[i],second.fd[i],&first.node[i],&second.node[i]);
    if (ok)
        ok=(first.marker<0 && second.marker<0) ||
           (first.marker>=0 && second.marker>=0 &&
            config_same_node(&first.marker_stat,&second.marker_stat) &&
            config_strict_mount(first.marker,second.marker,&first.marker_stat,&second.marker_stat));
    if (ok) rc=first.marker>=0 ? WORKSPACE_LITERAL_REPOSITORY : 0;
    workspace_literal_close(&second);
    workspace_literal_close(&first);
    return rc;
}
/* A third narrowly recognized root metadata class is not a generic read
 * path. Independently require one literal basename and exact extension. */
static int workspace_metadata_name(const char *name) {
    static const char extension[]=".code-workspace";
    size_t n=strlen(name),suffix=sizeof extension-1;
    if (n<suffix || n>MAX_COMPONENT_BYTES || strcmp(name+n-suffix,extension) ||
        !utf8((const unsigned char *)name)) return 0;
    for (const unsigned char *p=(const unsigned char *)name;*p;++p)
        if (*p=='/' || *p=='\\' || *p<32 || *p==127 ||
            (*p==0xc2 && p[1]>=0x80 && p[1]<=0x9f) ||
            (*p==0xef && p[1]==0xbf && p[2]==0xbd)) return 0;
    return 1;
}
int main(int argc,char **argv) {
    int project_config=argc==3 && !strcmp(argv[1],"--read-project-config");
    int project_modules=argc==3 && !strcmp(argv[1],"--read-project-gitmodules");
    int project_workspace=argc==4 && !strcmp(argv[1],"--read-project-workspace");
    int workspace_literal=argc==4 && !strcmp(argv[1],"--observe-workspace-leading-space-folder");
    if (workspace_literal) {
        if (argv[2][0]!='/' || argv[2][1]=='/' || strlen(argv[2])>MAX_PATH_BYTES ||
            !utf8((const unsigned char *)argv[2])) return CONFIG_REFUSED;
        for (const unsigned char *p=(const unsigned char *)argv[2];*p;++p)
            if (*p<32 || *p==127 || (*p==0xc2 && p[1]>=0x80 && p[1]<=0x9f))
                return CONFIG_REFUSED;
        return observe_workspace_literal(argv[2],argv[3]);
    }
    if (project_config || project_modules || project_workspace) {
        // Two fixed literal leaves and one validated root editor-metadata
        // basename class. Never resolve an arbitrary supplied path.
        if (project_workspace && !workspace_metadata_name(argv[3])) return 2;
        if (argv[2][0]!='/' || strlen(argv[2])>MAX_PATH_BYTES ||
            !utf8((const unsigned char *)argv[2])) return 2;
        signal(SIGPIPE,SIG_IGN);
        return read_project_metadata(argv[2],project_config?"t3.json":
            project_modules?".gitmodules":argv[3],project_config);
    }
    struct scan state={0}; struct statx rootstat;
    char path[MAX_PATH_BYTES+1];
    int observe_ignore=argc==3 && !strcmp(argv[1],"--scan-with-ignore-observation");
    int scan=observe_ignore || (argc==3 && !strcmp(argv[1],"--scan"));
    int origin=argc==3 && !strcmp(argv[1],"--read-import-origin-config");
    int owned=argc==5 && !strcmp(argv[1],"--read-identity");
    int docx=(argc==4 || argc==5) && !strcmp(argv[1],"--read-docx");
    int read=docx || owned || (argc==4 && !strcmp(argv[1],"--read"));
    if ((!scan && !read && !origin) || argv[2][0]!='/' || !argv[2][1] ||
        strlen(argv[2])>MAX_PATH_BYTES || !utf8((const unsigned char *)argv[2]) ||
        (read && (!argv[3][0] || argv[3][0]=='/' || strlen(argv[3])>MAX_PATH_BYTES ||
                  !utf8((const unsigned char *)argv[3])))) return 2;
    signal(SIGPIPE,SIG_IGN);
    int base=open("/",O_PATH|O_DIRECTORY|O_NOFOLLOW|O_CLOEXEC);
    if (base<0) return 3;
    int anchor=walk(base,argv[2]+1,0);
    if (anchor<0) return 4;
    if (!metadata(anchor,&rootstat) || (state.procfd=proc_fd())<0) return 3;
    state.mount=statx_mnt_id(&rootstat);
    if (origin) return read_import_origin_config(&state,anchor,argv[2]);
    if (docx) return read_docx(&state,anchor,argv[2],argv[3],argc==5?argv[4]:NULL);
    if (scan) {
        if (!scan_dir(&state,anchor,path,0,0)) return 5;
        uint32_t status=(uint32_t)state.status;
        if (observe_ignore && state.unknown_ignore) status|=2u;
        if (!emit(0,status,NULL,NULL) || fflush(stdout)<0) return 5;
    } else {
        struct statx st; size_t used;
        int fd=read_probe(anchor,argv[3],state.mount);
        if (fd<0 || !regular(fd,&st)) return 4;
        if (owned) {
            char identity[64];
            int length=snprintf(identity,sizeof identity,"%ju:%ju",
                (uintmax_t)makedev(st.stx_dev_major,st.stx_dev_minor),(uintmax_t)st.stx_ino);
            if (length<=0 || (size_t)length>=sizeof identity || strcmp(identity,argv[4])) return 4;
        }
        if (!snapshot(&state,fd,&st,&used)) return 4;
        close(fd);
        if (fwrite(state.bytes,1,used,stdout)!=used || fflush(stdout)<0) return 5;
    }
    close(anchor); close(state.procfd);
    return 0;
}
