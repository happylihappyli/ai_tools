namespace engine {
    class Engine {
    public:
        void Init();
        void Step();
        void Shutdown();
    };

    void Engine::Init() {
        Step();
    }

    void Engine::Step() {
        Shutdown();
    }

    void Engine::Shutdown() {
        printf("engine shutdown\n");
    }
}