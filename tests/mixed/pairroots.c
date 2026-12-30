// Mono 6.12 / Linux diagnostic for Retention.exe and Lifecycle.exe only.
// Uses profiler notifications, never obtains new managed handles to test data.
// The fixed buffers contain addresses only during one process. Log type names,
// slot offsets and weak reference sequence numbers rather than addresses.
#define _GNU_SOURCE
#include <mono/metadata/profiler.h>
#include <mono/metadata/mono-gc.h>
#include <mono/metadata/class.h>
#include <stdint.h>
#include <string.h>
#include <stdio.h>
#include <pthread.h>
#include <unistd.h>

#define LIMIT 524288
#define WATCH 512
typedef struct { void *from, *to; MonoClass *klass; uintptr_t offset; } Edge;
typedef struct { void *object; const char *type; } Target;
static Edge edges[LIMIT], roots[LIMIT];
static Target targets[WATCH];
static int ne,nr,nt,truncated,cycle;
static pthread_t main_thread;
static uintptr_t stack_lo,stack_hi;
static void *pairs[WATCH];
static int created;

// A weak handle is created by the test once per displayed pair.
static void weak(MonoProfiler *p,uint32_t handle,MonoGCHandleType kind,MonoObject *o)
{
    if(kind!=MONO_GC_HANDLE_WEAK || !o || !pthread_equal(main_thread,pthread_self())) return;
    if(strcmp(mono_class_get_name(mono_object_get_class(o)),"PagePair")) return;
    if(created<WATCH) pairs[created++]=o;
}
static void moved(MonoProfiler *p,MonoObject *const *objects,uint64_t n)
{
    for(uint64_t i=0;i+1<n;i+=2)
        for(int j=0;j<created;j++)
            if(pairs[j]==objects[i]) pairs[j]=objects[i+1];
}
static void collect_roots(MonoProfiler *p,uint64_t n,const mono_byte *const *addr,MonoObject *const *obj)
{
    for(uint64_t i=0;i<n;i++) {
        if(nr==LIMIT) {truncated=1; break;}
        roots[nr++]=(Edge){(void*)addr[i],obj[i],NULL,0};
    }
}
static int visit(MonoObject *o,MonoClass *k,uintptr_t size,uintptr_t n,MonoObject **refs,uintptr_t *offs,void *data)
{
    const char *type=mono_class_get_name(k);
    if(size && (!strcmp(type,"PagePair") || !strcmp(type,"RenderSession"))) {
        if(nt<WATCH) targets[nt++]=(Target){o,type};
        else truncated=1;
    }
    for(uintptr_t i=0;i<n;i++) {
        if(ne==LIMIT) {truncated=1; break;}
        edges[ne++]=(Edge){o,refs[i],k,offs[i]};
    }
    return 0;
}
static void *path[8];
static int budget;
static void parents(void *o,int depth)
{
    if(depth>=8 || budget<=0) return;
    for(int n=0;n<depth;n++) if(path[n]==o) return;
    path[depth]=o;
    --budget;
    for(int j=0;j<nr;j++) if(roots[j].to==o) {
        uintptr_t addr=(uintptr_t)roots[j].from;
        dprintf(2,"  depth=%d GC-root=%s\n",depth,addr>=stack_lo && addr<stack_hi?"main-stack":"other");
    }
    for(int j=0;j<ne && budget>0;j++) if(edges[j].to==o) {
        dprintf(2,"  depth=%d parent=%s offset=%lu\n",depth,mono_class_get_name(edges[j].klass),(unsigned long)edges[j].offset);
        parents(edges[j].from,depth+1);
    }
}
static void collect(MonoProfiler *p,MonoProfilerGCEvent event,uint32_t gen,mono_bool serial)
{
    if(event==MONO_GC_EVENT_POST_STOP_WORLD) {ne=nt=nr=truncated=0; cycle++;}
    if(event!=MONO_GC_EVENT_PRE_START_WORLD || !gen || !created) return;
    mono_gc_walk_heap(0,visit,NULL);
    dprintf(2,"gc=%d opens=%d targets=%d truncated=%d\n",cycle,created,nt,truncated);
    for(int i=0;i<nt;i++) {
        void *o=targets[i].object;
        int idx=0,out=0;
        for(int j=0;j<created;j++) if(pairs[j]==o) idx=j+1;
        for(int j=0;j<ne;j++) if(edges[j].from==o) out++;
        dprintf(2,"%s index=%d outgoing=%d\n",targets[i].type,idx,out);
        budget=24;
        parents(o,0);
    }
}
void mono_profiler_init_pair(const char *desc)
{
    main_thread=pthread_self();
    pthread_attr_t attr;
    void *base; size_t size;
    pthread_getattr_np(main_thread,&attr);
    pthread_attr_getstack(&attr,&base,&size);
    stack_lo=(uintptr_t)base; stack_hi=stack_lo+size;
    pthread_attr_destroy(&attr);
    MonoProfilerHandle h=mono_profiler_create(NULL);
    mono_profiler_set_gc_handle_created_callback(h,weak);
    mono_profiler_set_gc_moves_callback(h,moved);
    mono_profiler_set_gc_roots_callback(h,collect_roots);
    mono_profiler_set_gc_event_callback(h,collect);
}
